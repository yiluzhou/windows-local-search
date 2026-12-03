using System.Collections.Concurrent;
using LocalSearch.Core;
using LocalSearch.Core.Imaging;
using LocalSearch.Core.Model;
using LocalSearch.Indexing.Crawl;
using LocalSearch.Indexing.Extract;
using LocalSearch.Storage;
using Microsoft.Extensions.Logging;

namespace LocalSearch.Indexing.Pipeline;

public sealed record IndexerDependencies(
    Catalog Catalog,
    ThumbStore Thumbs,
    SemanticIndexes Semantic,
    IImageDecoder Decoder,
    IShellThumbnailProvider Shell,
    IPdfRenderer Pdf,
    IOcrEngine Ocr,
    Func<IImageEmbedder?> ImageEmbedder,
    Func<ITextEmbedder?> TextEmbedder,
    Func<IImageCaptioner?> Captioner);

public sealed record IndexerActivity(
    bool Paused,
    bool Scanning,
    string? ScanningRoot,
    long Discovered,
    string? CurrentStage,
    long Processed,
    double ItemsPerMinute,
    DateTimeOffset StartedAt,
    IReadOnlyList<InFlightWork> InFlight);

public sealed record InFlightWork(string Pass, string Name, double Seconds);

/// <summary>
/// Background indexing: reconciles roots with the disk, watches for changes, and runs the per-stage
/// workers (thumbnails + image embeddings, text extraction, OCR, text vectors, captions). Every write is
/// guarded by the item revision so stale results never overwrite newer data.
/// </summary>
public sealed partial class Indexer : IAsyncDisposable
{
    private const int MediaBatch = 48;
    private const int TextBatch = 24;
    private const int EmbedBatch = 16;
    private const int MaxChunksForVectors = 64;
    private static readonly TimeSpan IdleWait = TimeSpan.FromSeconds(30);

    private readonly IndexerDependencies _d;
    private readonly ILogger _log;
    private readonly WorkSignal _signal = new();
    private readonly PauseGate _pause = new();
    private readonly VolumeGate _volumes = new();
    private readonly ConcurrentQueue<long?> _scanRequests = new();
    private readonly SemaphoreSlim _scanWake = new(0);
    private readonly Dictionary<long, RootWatcher> _watchers = [];
    private readonly Lock _watcherGate = new();
    private CancellationTokenSource? _cts;
    private Task[] _tasks = [];
    private WorkerPlan _plan = WorkerPlan.For(CpuBudget.Balanced);
    private string? _textPromptModel;

    private volatile bool _scanning;
    private volatile string? _scanningRoot;
    private long _discovered;
    private long _processed;
    private volatile string? _currentStage;
    private readonly DateTimeOffset _startedAt = DateTimeOffset.UtcNow;
    private readonly ConcurrentQueue<(DateTimeOffset At, long Count)> _rate = new();
    private readonly ConcurrentDictionary<(string, long), (string Pass, string Name, DateTimeOffset Started)> _inflight = new();

    private Tracker Track(string pass, StageWork w)
    {
        _inflight[(pass, w.Id)] = (pass, Path.GetFileName(w.Path), DateTimeOffset.UtcNow);
        return new Tracker(this, (pass, w.Id));
    }

    private readonly struct Tracker(Indexer owner, (string, long) key) : IDisposable
    {
        public void Dispose() => owner._inflight.TryRemove(key, out _);
    }

    public Indexer(IndexerDependencies dependencies, ILogger<Indexer> log)
    {
        _d = dependencies;
        _log = log;
    }

    public event Action? Changed;

    public CpuBudget Budget
    {
        get;
        set
        {
            field = value;
            _plan = WorkerPlan.For(value);
            _volumes.PerVolume = _plan.ReadersPerVolume;
        }
    } = CpuBudget.Balanced;

    public bool OcrEnabled { get; set; } = true;

    public bool CaptionsEnabled { get; set; }

    public int OnnxThreads => _plan.OnnxThreads;

    public IndexerActivity Activity
    {
        get
        {
            var now = DateTimeOffset.UtcNow;
            while (_rate.TryPeek(out var head) && now - head.At > TimeSpan.FromMinutes(1))
            {
                _rate.TryDequeue(out _);
            }

            var perMinute = 0d;
            if (_rate.TryPeek(out var first))
            {
                var span = Math.Max(5, (now - first.At).TotalSeconds);
                perMinute = (Interlocked.Read(ref _processed) - first.Count) / span * 60;
            }

            var inflight = _inflight.Values.Select(v => new InFlightWork(v.Pass, v.Name, Math.Round((now - v.Started).TotalSeconds, 1)))
                .OrderByDescending(v => v.Seconds).Take(12).ToList();
            return new IndexerActivity(_pause.IsPaused, _scanning, _scanningRoot, Interlocked.Read(ref _discovered), _currentStage,
                Interlocked.Read(ref _processed), Math.Round(perMinute), _startedAt, inflight);
        }
    }

    public void Start()
    {
        if (_cts is not null)
        {
            return;
        }

        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        foreach (var root in _d.Catalog.GetRoots().Where(r => r.Enabled))
        {
            _scanRequests.Enqueue(root.Id);
        }

        _scanWake.Release();
        _tasks =
        [
            Task.Run(() => ScanLoopAsync(ct), ct),
            Task.Run(() => RunPassAsync("media", MediaPassAsync, ct), ct),
            Task.Run(() => RunPassAsync("text", TextPassAsync, ct), ct),
            Task.Run(() => RunPassAsync("preview", PreviewPassAsync, ct), ct),
            Task.Run(() => RunPassAsync("ocr", OcrPassAsync, ct), ct),
            Task.Run(() => RunPassAsync("textvec", TextVecPassAsync, ct), ct),
            Task.Run(() => RunPassAsync("caption", CaptionPassAsync, ct), ct),
        ];
        RefreshWatchers();
    }

    public void Pause()
    {
        _pause.Pause();
        Changed?.Invoke();
    }

    public void Resume()
    {
        _pause.Resume();
        _signal.Pulse();
        Changed?.Invoke();
    }

    /// <summary>Re-scan one root (or all when null), e.g. after adding a folder.</summary>
    public void RequestScan(long? rootId = null)
    {
        _scanRequests.Enqueue(rootId);
        _scanWake.Release();
        RefreshWatchers();
    }

    /// <summary>New capabilities (e.g. a model was installed) or settings changed: wake all workers.</summary>
    public void Poke() => _signal.Pulse();

    public void RefreshWatchers()
    {
        lock (_watcherGate)
        {
            var roots = _d.Catalog.GetRoots().Where(r => r.Enabled).ToDictionary(r => r.Id);
            foreach (var id in _watchers.Keys.Where(id => !roots.ContainsKey(id)).ToList())
            {
                _watchers[id].Dispose();
                _watchers.Remove(id);
            }

            foreach (var root in roots.Values.Where(r => !_watchers.ContainsKey(r.Id)))
            {
                try
                {
                    _watchers[root.Id] = new RootWatcher(root, this, _log);
                }
                catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException)
                {
                    LogWatcherFailed(_log, root.Id, ex.Message);
                }
            }
        }
    }

    // ------------------------------------------------------------------ scanning

    private async Task ScanLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            await _scanWake.WaitAsync(ct).ConfigureAwait(false);
            var targets = new HashSet<long>();
            var all = false;
            while (_scanRequests.TryDequeue(out var r))
            {
                if (r is null)
                {
                    all = true;
                }
                else
                {
                    targets.Add(r.Value);
                }
            }

            var roots = _d.Catalog.GetRoots().Where(r => r.Enabled && (all || targets.Contains(r.Id))).ToList();
            foreach (var root in roots)
            {
                await _pause.WaitIfPausedAsync(ct).ConfigureAwait(false);
                await ScanRootAsync(root, ct).ConfigureAwait(false);
            }
        }
    }

    private async Task ScanRootAsync(RootInfo root, CancellationToken ct)
    {
        if (!Directory.Exists(root.Path))
        {
            LogRootMissing(_log, root.Id);
            return;
        }

        _scanning = true;
        _scanningRoot = root.Label;
        Changed?.Invoke();
        var started = DateTimeOffset.UtcNow;
        long count = 0;
        try
        {
            var gen = await _d.Catalog.BeginScanAsync(root.Id).ConfigureAwait(false);
            var rules = new ExcludeRules(root.Excludes);
            var channel = System.Threading.Channels.Channel.CreateBounded<List<DiscoveredEntry>>(4);
            var producer = Task.Run(async () =>
            {
                try
                {
                    foreach (var batch in Crawler.Walk(root.Path, rules, 2000, ct))
                    {
                        await channel.Writer.WriteAsync(batch, ct).ConfigureAwait(false);
                    }
                }
                finally
                {
                    channel.Writer.Complete();
                }
            }, ct);

            await foreach (var batch in channel.Reader.ReadAllAsync(ct).ConfigureAwait(false))
            {
                await _d.Catalog.UpsertEntriesAsync(root.Id, gen, batch, ct).ConfigureAwait(false);
                count += batch.Count;
                Interlocked.Add(ref _discovered, batch.Count);
                _signal.Pulse();
                Changed?.Invoke();
            }

            await producer.ConfigureAwait(false);
            var removed = await _d.Catalog.RemoveUnseenAsync(root.Id, gen).ConfigureAwait(false);
            LogScanDone(_log, root.Id, count, removed, (DateTimeOffset.UtcNow - started).TotalSeconds);
        }
        finally
        {
            _scanning = false;
            _scanningRoot = null;
            _signal.Pulse();
            Changed?.Invoke();
        }
    }

    /// <summary>Applies watcher changes (called by <see cref="RootWatcher"/> after coalescing).</summary>
    internal async Task ApplyChangesAsync(RootInfo root, IReadOnlyCollection<string> paths, CancellationToken ct)
    {
        var rules = new ExcludeRules(root.Excludes);
        var gen = _d.Catalog.Db.Read(c =>
        {
            using var cmd = c.Cmd("SELECT scan_gen FROM roots WHERE id=@id").P("@id", root.Id);
            return cmd.ExecuteScalar() is long g ? g : 0;
        });
        var upserts = new List<DiscoveredEntry>();
        foreach (var path in paths)
        {
            ct.ThrowIfCancellationRequested();
            if (!path.StartsWith(root.Path, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            // Skip anything inside excluded folders.
            var rel = path[root.Path.Length..].Split('\\', StringSplitOptions.RemoveEmptyEntries);
            if (rel.Take(rel.Length - 1).Any(seg => rules.ExcludesFolder(seg, path)))
            {
                continue;
            }

            var entry = Crawler.Stat(path, rules);
            if (entry is null)
            {
                if (!File.Exists(path) && !Directory.Exists(path))
                {
                    await _d.Catalog.RemovePathAsync(path).ConfigureAwait(false);
                }

                continue;
            }

            upserts.Add(entry);
            if (entry.IsDir)
            {
                foreach (var batch in Crawler.Walk(entry.Path, rules, 2000, ct))
                {
                    upserts.AddRange(batch);
                }
            }
        }

        if (upserts.Count > 0)
        {
            await _d.Catalog.UpsertEntriesAsync(root.Id, gen, upserts, ct).ConfigureAwait(false);
        }

        _signal.Pulse();
        Changed?.Invoke();
    }

    // ------------------------------------------------------------------ pass runner

    private async Task RunPassAsync(string name, Func<CancellationToken, Task<int>> pass, CancellationToken ct)
    {
        // Let the first scan batch land before workers start polling.
        await Task.Delay(TimeSpan.FromSeconds(1), ct).ConfigureAwait(false);
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await _pause.WaitIfPausedAsync(ct).ConfigureAwait(false);
                var did = await pass(ct).ConfigureAwait(false);
                if (did == 0)
                {
                    if (_currentStage == name)
                    {
                        _currentStage = null;
                    }

                    await _signal.WaitAsync(IdleWait, ct).ConfigureAwait(false);
                }
                else
                {
                    _currentStage = name;
                    var total = Interlocked.Add(ref _processed, did);
                    _rate.Enqueue((DateTimeOffset.UtcNow, total));
                    Changed?.Invoke();
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                LogPassError(_log, ex, name);
                await Task.Delay(TimeSpan.FromSeconds(5), ct).ConfigureAwait(false);
            }
        }
    }

    private async Task<byte[]> ReadFileAsync(string path, CancellationToken ct)
    {
        using var _ = await _volumes.EnterAsync(path, ct).ConfigureAwait(false);
        await using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 128 * 1024, FileOptions.SequentialScan | FileOptions.Asynchronous);
        var len = fs.Length;
        if (len > int.MaxValue - 64)
        {
            throw new IOException("File too large.");
        }

        var buffer = new byte[len];
        await fs.ReadExactlyAsync(buffer, ct).ConfigureAwait(false);
        return buffer;
    }

    // ------------------------------------------------------------------ media (photos)

    private long _mediaCursor;

    private Task _mediaFinish = Task.CompletedTask;

    private sealed record DecodedWork(StageWork Work, DecodedImage Image, ImageFacts Facts, string Key);

    /// <summary>
    /// Photos: read once → EXIF + content key + thumbnail + 224px model input (decode in parallel);
    /// the next batch decodes while the previous batch is embedded on the CPU (pipelined).
    /// </summary>
    private async Task<int> MediaPassAsync(CancellationToken ct)
    {
        var embedder = _d.ImageEmbedder();
        var canEmbed = embedder?.IsReady == true;
        var batch = _d.Catalog.NextMediaWork(MediaBatch, _mediaCursor, canEmbed);
        if (batch.Count == 0)
        {
            await _mediaFinish.ConfigureAwait(false);
            if (_mediaCursor == 0)
            {
                return 0;
            }

            _mediaCursor = 0;
            batch = _d.Catalog.NextMediaWork(MediaBatch, 0, canEmbed);
            if (batch.Count == 0)
            {
                return 0;
            }
        }

        _mediaCursor = batch[^1].Id;
        if (canEmbed)
        {
            _d.Semantic.EnsureImages(embedder!.ModelId, embedder.Dim);
        }

        var decoded = new ConcurrentBag<DecodedWork>();
        var batchStart = System.Diagnostics.Stopwatch.GetTimestamp();
        long readTicks = 0, decodeTicks = 0, readBytes = 0;
        await Parallel.ForEachAsync(batch, new ParallelOptions { MaxDegreeOfParallelism = _plan.DecodeWorkers, CancellationToken = ct }, async (w, token) =>
        {
            await _pause.WaitIfPausedAsync(token).ConfigureAwait(false);
            using var tracked = Track("media", w);
            try
            {
                var t0 = System.Diagnostics.Stopwatch.GetTimestamp();
                var bytes = await ReadFileAsync(w.Path, token).ConfigureAwait(false);
                Interlocked.Add(ref readTicks, System.Diagnostics.Stopwatch.GetTimestamp() - t0);
                Interlocked.Add(ref readBytes, bytes.Length);
                t0 = System.Diagnostics.Stopwatch.GetTimestamp();
                var key = ContentKey.FromBytes(bytes);
                var facts = ImageFactsReader.Read(bytes);
                await using var ms = new MemoryStream(bytes, writable: false);
                var image = await _d.Decoder.DecodeAsync(ms, new ImageDecodeRequest(ThumbnailMaxSide: 360, ModelInputSize: canEmbed ? 224 : 0), token).ConfigureAwait(false);
                Interlocked.Add(ref decodeTicks, System.Diagnostics.Stopwatch.GetTimestamp() - t0);
                if (image.ThumbnailJpeg is not null)
                {
                    await _d.Thumbs.PutAsync(w.Id, image.ThumbnailWidth, image.ThumbnailHeight, image.ThumbnailJpeg).ConfigureAwait(false);
                }

                decoded.Add(new DecodedWork(w, image, facts with { Width = image.OriginalWidth, Height = image.OriginalHeight }, key));
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                await _d.Catalog.CompleteAsync(w, Stage.Thumb, CatalogSchema.Failed, Describe(ex)).ConfigureAwait(false);
                await _d.Catalog.CompleteAsync(w, Stage.Embed, CatalogSchema.Failed).ConfigureAwait(false);
            }
        }).ConfigureAwait(false);

        var decodeWall = System.Diagnostics.Stopwatch.GetElapsedTime(batchStart).TotalSeconds;
        var waitStart = System.Diagnostics.Stopwatch.GetTimestamp();
        // Wait for the previous batch's embedding, then embed this one in the background.
        await _mediaFinish.ConfigureAwait(false);
        LogMediaBatch(_log, batch.Count, decodeWall, readTicks * 1000.0 / System.Diagnostics.Stopwatch.Frequency / Math.Max(1, batch.Count),
            decodeTicks * 1000.0 / System.Diagnostics.Stopwatch.Frequency / Math.Max(1, batch.Count), readBytes / 1048576.0,
            System.Diagnostics.Stopwatch.GetElapsedTime(waitStart).TotalSeconds);
        var items = decoded.ToList();
        _mediaFinish = Task.Run(() => FinishMediaAsync(items, canEmbed ? embedder : null, ct), ct);
        return batch.Count;
    }

    private async Task FinishMediaAsync(List<DecodedWork> items, IImageEmbedder? embedder, CancellationToken ct)
    {
        var finishStart = System.Diagnostics.Stopwatch.GetTimestamp();
        try
        {
            var vectors = new float[items.Count][];
            if (embedder is not null)
            {
                // Reuse vectors of exact duplicates; embed the rest in batches.
                var todo = new List<int>();
                for (var i = 0; i < items.Count; i++)
                {
                    var existing = _d.Catalog.FindEmbeddingByContentKey(items[i].Key, embedder.ModelId);
                    if (existing is not null)
                    {
                        vectors[i] = existing;
                    }
                    else if (items[i].Image.ModelInput is not null)
                    {
                        todo.Add(i);
                    }
                }

                foreach (var chunk in todo.Chunk(EmbedBatch))
                {
                    ct.ThrowIfCancellationRequested();
                    var outs = embedder.EmbedImages(chunk.Select(i => items[i].Image.ModelInput!.Bgra).ToArray());
                    for (var j = 0; j < chunk.Length; j++)
                    {
                        vectors[chunk[j]] = outs[j];
                    }
                }
            }

            LogEmbedBatch(_log, items.Count, System.Diagnostics.Stopwatch.GetElapsedTime(finishStart).TotalSeconds);
            for (var i = 0; i < items.Count; i++)
            {
                var (w, image, facts, key) = items[i];
                var vec = vectors[i];
                float? textScore = null;
                var wantsOcr = false;
                if (vec is not null && embedder is not null)
                {
                    textScore = TextLikelihood(embedder, vec);
                    wantsOcr = OcrEnabled && textScore > OcrTextThreshold;
                }
                else if (embedder is null && OcrEnabled && w.Ext is "png" or "bmp" or "gif")
                {
                    wantsOcr = true; // likely screenshots when we can't ask the image model
                }

                var saved = await _d.Catalog.SaveMediaAsync(w, facts, key, image.ThumbnailJpeg is not null, vec, embedder?.ModelId, wantsOcr, textScore).ConfigureAwait(false);
                if (saved && vec is not null)
                {
                    _d.Semantic.Images?.Upsert(w.Id, w.Id, vec);
                }
            }

            Interlocked.Add(ref _processed, 0);
            Changed?.Invoke();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogPassError(_log, ex, "media-embed");
        }
    }

    /// <summary>
    /// Zero-shot "does this image mainly show readable text?" using SigLIP: softmax over text-like vs
    /// photo-like prompts. Returns P(text) in 0..1; OCR runs above <see cref="OcrTextThreshold"/>.
    /// </summary>
    private float TextLikelihood(IImageEmbedder embedder, float[] vec)
    {
        var (text, photo) = PromptVectors(embedder);
        var logits = text.Concat(photo).Select(p => (double)embedder.Logit(Core.Vectors.Dot(vec, p))).ToArray();
        var max = logits.Max();
        var exps = logits.Select(l => Math.Exp(l - max)).ToArray();
        var sumText = exps.Take(text.Length).Sum();
        return (float)(sumText / exps.Sum());
    }

    /// <summary>P(text) above which an image is OCR'd.</summary>
    public static float OcrTextThreshold { get; set; } = 0.5f;

    private static readonly string[] TextPrompts =
    [
        "a screenshot of a computer screen with text",
        "a scanned page of a document",
        "a photo of a receipt",
        "a page of printed text",
        "a presentation slide with text",
        "a whiteboard with handwriting",
        "a photo of a printed form",
        "a chart with labels",
        "a photo of a sign with words",
    ];

    private static readonly string[] PhotoPrompts =
    [
        "a photo of people",
        "a photo of a person",
        "a photo of a child",
        "a landscape photo",
        "a photo of an animal",
        "a photo of food",
        "a photo of a building",
        "a photo of a room",
        "a photo of a car",
        "a photo of plants and flowers",
        "a microscope image",
        "an abstract image",
        "a photo of an object",
        "a drawing or illustration",
    ];

    private (float[][] Text, float[][] Photo)? _promptVectors;

    private (float[][] Text, float[][] Photo) PromptVectors(IImageEmbedder embedder)
    {
        if (_promptVectors is null || _textPromptModel != embedder.ModelId)
        {
            _promptVectors = (TextPrompts.Select(embedder.EmbedText).ToArray(), PhotoPrompts.Select(embedder.EmbedText).ToArray());
            _textPromptModel = embedder.ModelId;
        }

        return _promptVectors.Value;
    }

    // ------------------------------------------------------------------ documents (text)

    private long _textCursor;

    private async Task<int> TextPassAsync(CancellationToken ct)
    {
        var batch = _d.Catalog.NextWork(Stage.Text, TextBatch, _textCursor);
        if (batch.Count == 0)
        {
            if (_textCursor == 0)
            {
                return 0;
            }

            _textCursor = 0;
            return await TextPassAsync(ct).ConfigureAwait(false);
        }

        _textCursor = batch[^1].Id;
        await Parallel.ForEachAsync(batch, new ParallelOptions { MaxDegreeOfParallelism = _plan.ExtractWorkers, CancellationToken = ct }, async (w, token) =>
        {
            await _pause.WaitIfPausedAsync(token).ConfigureAwait(false);
            using var tracked = Track("text", w);
            var handler = FileKinds.HandlerOf(w.Ext);
            try
            {
                var bytes = await ReadFileAsync(w.Path, token).ConfigureAwait(false);
                await _d.Catalog.SetContentKeyAsync(w, ContentKey.FromBytes(bytes)).ConfigureAwait(false);
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                timeout.CancelAfter(TimeSpan.FromSeconds(90));
                var result = await Task.Run(() => ContentExtractor.Extract(handler, bytes, timeout.Token), timeout.Token)
                    .WaitAsync(TimeSpan.FromSeconds(95), token).ConfigureAwait(false);
                await _d.Catalog.SaveChunksAsync(w, Stage.Text, ChunkSource.Body, result.Chunks, result.Facts, CatalogSchema.Done).ConfigureAwait(false);
                var scanned = handler == ContentHandler.Pdf && result.Facts?.Pages is > 0 && result.PagesWithoutText.Count * 2 >= Math.Min(result.Facts.Pages.Value, ContentExtractor.MaxPdfPages);
                if (scanned && OcrEnabled)
                {
                    await _d.Catalog.SetOcrPendingAsync(w).ConfigureAwait(false);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !token.IsCancellationRequested)
            {
                await _d.Catalog.CompleteAsync(w, Stage.Text, CatalogSchema.Failed, Describe(ex)).ConfigureAwait(false);
                await _d.Catalog.CompleteAsync(w, Stage.TextVec, CatalogSchema.NotApplicable).ConfigureAwait(false);
            }
        }).ConfigureAwait(false);
        return batch.Count;
    }

    // ------------------------------------------------------------------ OS / PDF thumbnails

    private long _previewCursor;

    private async Task<int> PreviewPassAsync(CancellationToken ct)
    {
        var batch = _d.Catalog.NextPreviewThumbWork(24, _previewCursor);
        if (batch.Count == 0)
        {
            if (_previewCursor == 0)
            {
                return 0;
            }

            _previewCursor = 0;
            return await PreviewPassAsync(ct).ConfigureAwait(false);
        }

        _previewCursor = batch[^1].Id;
        await Parallel.ForEachAsync(batch, new ParallelOptions { MaxDegreeOfParallelism = 2, CancellationToken = ct }, async (w, token) =>
        {
            await _pause.WaitIfPausedAsync(token).ConfigureAwait(false);
            using var tracked = Track("preview", w);
            try
            {
                PixelBuffer? px = null;
                px = await _d.Shell.GetThumbnailAsync(w.Path, 320, token).WaitAsync(TimeSpan.FromSeconds(30), token).ConfigureAwait(false);

                if (px is null && w.Ext == "pdf" && w.Size < 128L * 1024 * 1024)
                {
                    var bytes = await ReadFileAsync(w.Path, token).ConfigureAwait(false);
                    px = await _d.Pdf.RenderPageAsync(bytes, 0, 320, token).ConfigureAwait(false);
                }

                if (px is null)
                {
                    await _d.Catalog.SaveThumbStatusAsync(w, false, null, null).ConfigureAwait(false);
                    return;
                }

                var jpeg = await JpegEncoder(px, token).ConfigureAwait(false);
                await _d.Thumbs.PutAsync(w.Id, px.Width, px.Height, jpeg).ConfigureAwait(false);
                await _d.Catalog.SaveThumbStatusAsync(w, true, w.Kind == ItemKind.Video ? px.Width : null, w.Kind == ItemKind.Video ? px.Height : null).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                await _d.Catalog.SaveThumbStatusAsync(w, false, null, null).ConfigureAwait(false);
            }
        }).ConfigureAwait(false);
        return batch.Count;
    }

    /// <summary>Set by the host: encodes pixels to JPEG (platform specific).</summary>
    public Func<PixelBuffer, CancellationToken, Task<byte[]>> JpegEncoder { get; set; } = (_, _) => throw new InvalidOperationException("No JPEG encoder configured.");

    // ------------------------------------------------------------------ OCR

    private long _ocrCursor;

    private async Task<int> OcrPassAsync(CancellationToken ct)
    {
        if (!OcrEnabled || !_d.Ocr.IsReady)
        {
            return 0;
        }

        var batch = _d.Catalog.NextWork(Stage.Ocr, 8, _ocrCursor);
        if (batch.Count == 0)
        {
            if (_ocrCursor == 0)
            {
                return 0;
            }

            _ocrCursor = 0;
            return await OcrPassAsync(ct).ConfigureAwait(false);
        }

        _ocrCursor = batch[^1].Id;
        foreach (var w in batch)
        {
            await _pause.WaitIfPausedAsync(ct).ConfigureAwait(false);
            using var tracked = Track("ocr", w);
            try
            {
                var chunker = new Chunker(ChunkSource.Ocr);
                var bytes = await ReadFileAsync(w.Path, ct).ConfigureAwait(false);
                if (w.Kind == ItemKind.Image)
                {
                    await using var ms = new MemoryStream(bytes, writable: false);
                    var img = await _d.Decoder.DecodeAsync(ms, new ImageDecodeRequest(ThumbnailMaxSide: 0, ModelInputSize: 0, OcrMaxSide: 2400), ct).ConfigureAwait(false);
                    var r = img.OcrInput is null ? null : await _d.Ocr.RecognizeAsync(img.OcrInput, ct).ConfigureAwait(false);
                    chunker.Add(Clean(r?.Text));
                }
                else if (w.Ext == "pdf")
                {
                    var pages = Math.Min(await _d.Pdf.PageCountAsync(bytes, ct).ConfigureAwait(false), 30);
                    for (var p = 0; p < pages; p++)
                    {
                        var px = await _d.Pdf.RenderPageAsync(bytes, p, 2000, ct).ConfigureAwait(false);
                        if (px is null)
                        {
                            continue;
                        }

                        var r = await _d.Ocr.RecognizeAsync(px, ct).ConfigureAwait(false);
                        chunker.Add(Clean(r?.Text), p + 1);
                    }
                }

                await _d.Catalog.SaveChunksAsync(w, Stage.Ocr, ChunkSource.Ocr, chunker.Chunks, null, CatalogSchema.Done).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                await _d.Catalog.CompleteAsync(w, Stage.Ocr, CatalogSchema.Failed, Describe(ex)).ConfigureAwait(false);
            }
        }

        return batch.Count;
    }

    /// <summary>Drops OCR noise: keep only lines with a reasonable share of letters.</summary>
    private static string? Clean(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var lines = text.Split('\n').Where(l =>
        {
            var t = l.Trim();
            var letters = t.Count(c => char.IsLetter(c));
            return t.Length >= 2 && letters >= Math.Max(2, t.Length / 3);
        });
        var cleaned = string.Join('\n', lines);
        return cleaned.Count(char.IsLetter) >= 8 ? cleaned : null;
    }

    // ------------------------------------------------------------------ text vectors

    private long _tvecCursor;

    private async Task<int> TextVecPassAsync(CancellationToken ct)
    {
        var embedder = _d.TextEmbedder();
        if (embedder?.IsReady != true)
        {
            return 0;
        }

        _d.Semantic.EnsureChunks(embedder.ModelId, embedder.Dim);
        var batch = _d.Catalog.NextWork(Stage.TextVec, 16, _tvecCursor);
        if (batch.Count == 0)
        {
            if (_tvecCursor == 0)
            {
                return 0;
            }

            _tvecCursor = 0;
            return await TextVecPassAsync(ct).ConfigureAwait(false);
        }

        _tvecCursor = batch[^1].Id;
        foreach (var w in batch)
        {
            await _pause.WaitIfPausedAsync(ct).ConfigureAwait(false);
            var chunks = _d.Catalog.GetChunksForVectors(w.Id, MaxChunksForVectors);
            var results = new List<(long, float[])>();
            foreach (var group in chunks.Chunk(EmbedBatch))
            {
                ct.ThrowIfCancellationRequested();
                var texts = group.Select(c => "passage: " + (c.Text.Length > 1500 ? c.Text[..1500] : c.Text)).ToArray();
                var vecs = await Task.Run(() => embedder.EmbedPassages(texts), ct).ConfigureAwait(false);
                for (var i = 0; i < group.Length; i++)
                {
                    results.Add((group[i].ChunkId, vecs[i]));
                }
            }

            if (await _d.Catalog.SaveChunkVectorsAsync(w, embedder.ModelId, results).ConfigureAwait(false))
            {
                foreach (var (chunkId, vec) in results)
                {
                    _d.Semantic.Chunks?.Upsert(chunkId, w.Id, vec);
                }
            }
        }

        return batch.Count;
    }

    // ------------------------------------------------------------------ captions

    private long _captionCursor;

    private async Task<int> CaptionPassAsync(CancellationToken ct)
    {
        var captioner = _d.Captioner();
        if (!CaptionsEnabled || captioner?.IsReady != true)
        {
            return 0;
        }

        // Captions are the most expensive stage: only run when everything else is done.
        if (_scanning || _d.Catalog.CountPending(Stage.Thumb) > 0 || _d.Catalog.CountPending(Stage.Text) > 0 || _d.Catalog.CountPending(Stage.Embed) > 0)
        {
            return 0;
        }

        var batch = _d.Catalog.NextWork(Stage.Caption, 4, _captionCursor, ItemKind.Image);
        if (batch.Count == 0)
        {
            if (_captionCursor == 0)
            {
                return 0;
            }

            _captionCursor = 0;
            return await CaptionPassAsync(ct).ConfigureAwait(false);
        }

        _captionCursor = batch[^1].Id;
        foreach (var w in batch)
        {
            await _pause.WaitIfPausedAsync(ct).ConfigureAwait(false);
            try
            {
                var bytes = await ReadFileAsync(w.Path, ct).ConfigureAwait(false);
                await using var ms = new MemoryStream(bytes, writable: false);
                var small = await _d.Decoder.DecodeAsync(ms, new ImageDecodeRequest(ThumbnailMaxSide: 768, ModelInputSize: 0, JpegQuality: 0.9), ct).ConfigureAwait(false);
                var caption = small.ThumbnailJpeg is null ? null : await captioner.CaptionAsync(small.ThumbnailJpeg, ct).ConfigureAwait(false);
                IReadOnlyList<TextChunk> chunks = string.IsNullOrWhiteSpace(caption) ? [] : [new TextChunk(ChunkSource.Caption, null, 0, caption.Trim())];
                await _d.Catalog.SaveChunksAsync(w, Stage.Caption, ChunkSource.Caption, chunks, null, CatalogSchema.Done).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                await _d.Catalog.CompleteAsync(w, Stage.Caption, CatalogSchema.Failed, Describe(ex)).ConfigureAwait(false);
            }
        }

        return batch.Count;
    }

    private static string Describe(Exception ex) => ex is AggregateException { InnerException: { } inner } ? Describe(inner) : $"{ex.GetType().Name}: {ex.Message}";

    public async ValueTask DisposeAsync()
    {
        lock (_watcherGate)
        {
            foreach (var w in _watchers.Values)
            {
                w.Dispose();
            }

            _watchers.Clear();
        }

        if (_cts is not null)
        {
            await _cts.CancelAsync().ConfigureAwait(false);
            try
            {
                await Task.WhenAll(_tasks).WaitAsync(TimeSpan.FromSeconds(10)).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is OperationCanceledException or TimeoutException)
            {
            }

            _cts.Dispose();
        }

        _scanWake.Dispose();
    }

    [LoggerMessage(1001, LogLevel.Information, "Scan of root {RootId} done: {Count} entries, {Removed} removed, {Seconds:0.0}s")]
    private static partial void LogScanDone(ILogger log, long rootId, long count, int removed, double seconds);

    [LoggerMessage(1002, LogLevel.Warning, "Root {RootId} is not accessible; skipping scan")]
    private static partial void LogRootMissing(ILogger log, long rootId);

    [LoggerMessage(1003, LogLevel.Error, "Indexing pass {Pass} failed")]
    private static partial void LogPassError(ILogger log, Exception ex, string pass);

    [LoggerMessage(1005, LogLevel.Information, "media batch {Count}: decode wall {Wall:0.0}s, read {ReadMs:0}ms/img, decode {DecodeMs:0}ms/img, {Mb:0.0} MB, waited {Wait:0.0}s for embed")]
    private static partial void LogMediaBatch(ILogger log, int count, double wall, double readMs, double decodeMs, double mb, double wait);

    [LoggerMessage(1006, LogLevel.Information, "embed batch {Count}: {Seconds:0.0}s")]
    private static partial void LogEmbedBatch(ILogger log, int count, double seconds);

    [LoggerMessage(1004, LogLevel.Warning, "Could not watch root {RootId}: {Message}")]
    private static partial void LogWatcherFailed(ILogger log, long rootId, string message);
}
