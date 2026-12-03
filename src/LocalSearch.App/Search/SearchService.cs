using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using LocalSearch.Core;
using LocalSearch.Core.Imaging;
using LocalSearch.Core.Model;
using LocalSearch.Core.Query;
using LocalSearch.Core.Search;
using LocalSearch.Core.Text;
using LocalSearch.Storage;

namespace LocalSearch.App.Search;

public sealed record SearchRequest(
    string? Q,
    string? Kind = null,
    string? Ext = null,
    string? Date = null,
    string? Folder = null,
    string? Sort = null,
    string? Drop = null,
    int Offset = 0,
    int Limit = 60,
    bool Refine = false);

/// <summary>
/// Orchestrates a search: interpret → (optional LLM refine) → run lexical + semantic channels with
/// hard filters → fuse → page, facets, snippets and "why it matched" reasons.
/// </summary>
public sealed partial class SearchService
{
    public const int MaxCandidates = 1500;

    /// <summary>Minimum SigLIP cosine for a visual hit (below this images are unrelated).</summary>
    public static double VisualMinCosine { get; set; } = 0.045;

    /// <summary>Cosine penalty for text-heavy images when the request is about a visual scene.</summary>
    public static double TextHeavyPenalty { get; set; } = 0.03;

    [System.Text.RegularExpressions.GeneratedRegex(@"screenshot|text|document|receipt|invoice|slide|chart|graph|table|sign|menu|poster|page|note|letter|form|whiteboard|diagram|map|截图|文字|文档|发票|海报|图表", System.Text.RegularExpressions.RegexOptions.IgnoreCase)]
    private static partial System.Text.RegularExpressions.Regex TextIntent();

    /// <summary>Visual hits must be within this cosine distance of the best hit.</summary>
    public static double VisualWindow { get; set; } = 0.045;
    private static readonly TimeSpan CacheLifetime = TimeSpan.FromSeconds(90);

    private readonly Catalog _catalog;
    private readonly SemanticIndexes _semantic;
    private readonly IImageEmbedder _images;
    private readonly ITextEmbedder _texts;
    private readonly IImageDecoder _decoder;
    private readonly QueryInterpreter _interpreter = new();
    private readonly IQueryPlanner? _planner;
    private readonly ConcurrentDictionary<string, (DateTimeOffset At, Ranked Ranked)> _cache = new();

    public SearchService(Catalog catalog, SemanticIndexes semantic, IImageEmbedder images, ITextEmbedder texts, IImageDecoder decoder, IQueryPlanner? planner = null)
    {
        _catalog = catalog;
        _semantic = semantic;
        _images = images;
        _texts = texts;
        _decoder = decoder;
        _planner = planner;
    }

    private sealed record Ranked(QueryPlan Plan, List<(FusedHit Hit, ItemRow Row)> Items, int Total, FacetsDto Facets, IReadOnlyList<string> Notices);

    public QueryPlan Interpret(SearchRequest req) => ApplyOverrides(_interpreter.Interpret(req.Q), req);

    public async Task<SearchResponse> SearchAsync(SearchRequest req, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var plan = Interpret(req);
        var canRefine = _planner?.IsReady == true && !string.IsNullOrWhiteSpace(req.Q) && (plan.IsNatural || plan.Confidence < 0.7);
        if (req.Refine && _planner?.IsReady == true && !string.IsNullOrWhiteSpace(req.Q))
        {
            var refined = await _planner.RefineAsync(req.Q!, plan, ct).ConfigureAwait(false);
            if (refined is not null)
            {
                plan = ApplyOverrides(refined, req);
                canRefine = false;
            }
        }

        var limit = Math.Clamp(req.Limit, 1, 200);
        var offset = Math.Clamp(req.Offset, 0, MaxCandidates);
        if (plan.IsEmpty)
        {
            return new SearchResponse(plan.ToDto(), [], 0, 0, new FacetsDto([], [], []), sw.ElapsedMilliseconds, [], false);
        }

        var key = CacheKey(plan);
        Ranked ranked;
        if (_cache.TryGetValue(key, out var cached) && DateTimeOffset.UtcNow - cached.At < CacheLifetime)
        {
            ranked = cached.Ranked;
        }
        else
        {
            ranked = await Task.Run(() => Rank(plan, ct), ct).ConfigureAwait(false);
            _cache[key] = (DateTimeOffset.UtcNow, ranked);
            if (_cache.Count > 48)
            {
                foreach (var old in _cache.OrderBy(p => p.Value.At).Take(16))
                {
                    _cache.TryRemove(old.Key, out _);
                }
            }
        }

        var page = ranked.Items.Skip(offset).Take(limit).Select(x => BuildResult(x.Hit, x.Row, ranked.Plan)).ToList();
        return new SearchResponse(ranked.Plan.ToDto(), page, ranked.Total, offset, ranked.Facets, sw.ElapsedMilliseconds, ranked.Notices, canRefine);
    }

    public void InvalidateCache() => _cache.Clear();

    // ------------------------------------------------------------------ ranking

    private Ranked Rank(QueryPlan plan, CancellationToken ct)
    {
        var notices = new List<string>();
        var hasSemantic = !string.IsNullOrWhiteSpace(plan.SemanticText);

        // Filters only ("photos from 2019"): browse in date order.
        if (!plan.HasLexical && !hasSemantic)
        {
            var rows = _catalog.Browse(plan, plan.Sort == SortOrder.Relevance ? SortOrder.Newest : plan.Sort, 0, MaxCandidates);
            var total = (int)Math.Min(int.MaxValue, _catalog.CountFiltered(plan));
            var items = rows.Select((r, i) => (new FusedHit(r.Id, 1.0 / (i + 1), new Dictionary<Channel, ChannelHit>()), r)).ToList();
            return new Ranked(plan, items, total, Facets(items.Select(x => x.r)), notices);
        }

        var allowImages = plan.Kinds.Count == 0 || plan.Kinds.Contains(ItemKind.Image);
        var allowDocs = plan.Kinds.Count == 0 || plan.Kinds.Overlaps([ItemKind.Document, ItemKind.Spreadsheet, ItemKind.Presentation]);
        var imageOnly = plan.Kinds.Count == 1 && plan.Kinds.Contains(ItemKind.Image);
        var semanticWords = hasSemantic ? plan.SemanticText!.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length : 0;
        var natural = plan.IsNatural || semanticWords >= 3;
        var channels = new List<ChannelResult>();
        var timings = new Dictionary<string, double>();
        var hasFilters = _catalog.HasFilters(plan);
        // Start the expensive parts in parallel: query embeddings and the filter set.
        var siglipTask = hasSemantic && allowImages && _images.IsReady ? Task.Run(() => CachedEmbedding("s:" + plan.SemanticText, () => _images.EmbedText(plan.SemanticText!)), ct) : null;
        var e5Task = hasSemantic && allowDocs && !imageOnly && _texts.IsReady ? Task.Run(() => CachedEmbedding("e:" + plan.SemanticText, () => _texts.EmbedQuery(plan.SemanticText!)), ct) : null;
        var filterTask = hasFilters && hasSemantic ? Task.Run(() => _catalog.FilteredIds(plan), ct) : null;
        HashSet<long> Filtered() => filterTask!.GetAwaiter().GetResult();

        if (plan.HasLexical)
        {
            ct.ThrowIfCancellationRequested();
            var t0 = Stopwatch.GetTimestamp();
            var names = _catalog.SearchNames(plan, 400).Select(h => new ChannelHit(h.ItemId, h.Score)).ToList();
            channels.Add(new ChannelResult(Channel.Name, natural ? 0.6 : 1.3, names));
            timings["name"] = Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
            t0 = Stopwatch.GetTimestamp();
            var text = _catalog.SearchText(plan, 400, any: natural).Select(h => new ChannelHit(h.ItemId, h.Score, h.ChunkId)).ToList();
            channels.Add(new ChannelResult(Channel.Text, natural ? 0.8 : 1.0, text));
            timings["text"] = Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
        }

        if (hasSemantic && allowImages)
        {
            if (siglipTask is not null && _semantic.Images is { Count: > 0 } imageIndex)
            {
                ct.ThrowIfCancellationRequested();
                var t0 = Stopwatch.GetTimestamp();
                var q = siglipTask!.GetAwaiter().GetResult();
                timings["siglip-text"] = Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
                t0 = Stopwatch.GetTimestamp();
                var filter = hasFilters ? Filtered() : null;
                var raw = imageIndex.Search(q, 600, -1f, filter is null ? null : filter.Contains)
                    .Select(h => new ChannelHit(h.ItemId, h.Score)).ToList();
                // SigLIP can "read": screenshots that merely contain the query words score high.
                // Unless the request is about text-like images, push text-heavy images down.
                if (!TextIntent().IsMatch(plan.SemanticText!))
                {
                    var textHeavy = _catalog.TextHeavyImages(raw.Select(h => h.ItemId), 0.9);
                    raw = raw.Select(h => textHeavy.Contains(h.ItemId) ? h with { Score = h.Score - TextHeavyPenalty } : h)
                        .OrderByDescending(h => h.Score).ToList();
                }

                // SigLIP cosines for real matches are small (~0.08–0.15) and long descriptions score lower,
                // so keep hits close to the best one, above an absolute "unrelated" floor.
                var kept = Fusion.Floor(raw, absoluteMin: VisualMinCosine, maxGapFromTop: VisualWindow).Take(300)
                    .Select(h => h with { Score = _images.Probability((float)h.Score) }).ToList();
                timings["visual"] = Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
                var lexicalHits = channels.Where(c => c.Channel is Channel.Name or Channel.Text).Sum(c => c.Hits.Count);
                var visualWeight = imageOnly ? 2.0 : natural ? 1.6 : lexicalHits > 0 ? 0.5 : 1.0;
                channels.Add(new ChannelResult(Channel.Visual, visualWeight, kept));
            }
            else if (imageOnly || natural)
            {
                notices.Add(_images.IsReady ? "images-indexing" : "image-ai-missing");
            }
        }

        if (e5Task is not null && _semantic.Chunks is { Count: > 0 } chunkIndex)
        {
            ct.ThrowIfCancellationRequested();
            var t0 = Stopwatch.GetTimestamp();
            var q = e5Task!.GetAwaiter().GetResult();
            timings["e5-text"] = Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
            t0 = Stopwatch.GetTimestamp();
            var filter = hasFilters ? Filtered() : null;
            var best = new Dictionary<long, ChannelHit>();
            foreach (var h in chunkIndex.Search(q, 800, 0.78f, filter is null ? null : filter.Contains))
            {
                if (!best.TryGetValue(h.ItemId, out var cur) || h.Score > cur.Score)
                {
                    best[h.ItemId] = new ChannelHit(h.ItemId, h.Score, h.Key);
                }
            }

            var kept = Fusion.Floor(best.Values, 0.80, maxGapFromTop: natural ? 0.07 : 0.05).Take(300).ToList();
            timings["meaning"] = Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
            channels.Add(new ChannelResult(Channel.Meaning, natural ? 1.2 : 0.7, kept));
        }

        var tf = Stopwatch.GetTimestamp();
        var fused = Fusion.Combine(channels, ExactNameBoosts(plan, channels));
        var rowsById = _catalog.GetItems(fused.Take(MaxCandidates).Select(f => f.ItemId));
        var list = fused.Where(f => rowsById.ContainsKey(f.ItemId)).Take(MaxCandidates).Select(f => (f, rowsById[f.ItemId])).ToList();
        if (plan.Sort != SortOrder.Relevance)
        {
            list = (plan.Sort switch
            {
                SortOrder.Newest => list.OrderByDescending(x => x.Item2.TakenMs ?? x.Item2.MtimeMs),
                SortOrder.Oldest => list.OrderBy(x => x.Item2.TakenMs ?? x.Item2.MtimeMs),
                SortOrder.Largest => list.OrderByDescending(x => x.Item2.Size),
                _ => list.OrderBy(x => x.Item2.Name, StringComparer.OrdinalIgnoreCase),
            }).ToList();
        }

        timings["fuse+rows"] = Stopwatch.GetElapsedTime(tf).TotalMilliseconds;
        LastTimings = timings;
        return new Ranked(plan, list, list.Count, Facets(list.Select(x => x.Item2)), notices);
    }

    private readonly ConcurrentDictionary<string, float[]> _embeddingCache = new(StringComparer.Ordinal);

    private float[] CachedEmbedding(string key, Func<float[]> compute)
    {
        if (_embeddingCache.TryGetValue(key, out var v))
        {
            return v;
        }

        v = compute();
        if (_embeddingCache.Count > 256)
        {
            _embeddingCache.Clear();
        }

        _embeddingCache[key] = v;
        return v;
    }

    /// <summary>Loads the query encoders so the first AI search is fast.</summary>
    public void WarmUp()
    {
        try
        {
            if (_images.IsReady)
            {
                _images.EmbedText("warm up");
            }

            if (_texts.IsReady)
            {
                _texts.EmbedQuery("warm up");
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or Microsoft.ML.OnnxRuntime.OnnxRuntimeException)
        {
            // Models may be mid-download; the first real query will load them.
        }
    }

    /// <summary>Per-channel timings of the most recent ranking (diagnostics).</summary>
    public IReadOnlyDictionary<string, double> LastTimings { get; private set; } = new Dictionary<string, double>();

    private Dictionary<long, double>? ExactNameBoosts(QueryPlan plan, List<ChannelResult> channels)
    {
        var name = channels.FirstOrDefault(c => c.Channel == Channel.Name);
        if (name is null || plan.Terms.Count == 0)
        {
            return null;
        }

        // The name channel's own score already ranks exact matches first; give them a fused bonus too.
        return name.Hits.Where(h => h.Score >= 100).ToDictionary(h => h.ItemId, _ => 0.05);
    }

    private static FacetsDto Facets(IEnumerable<ItemRow> rows)
    {
        var list = rows.ToList();
        var kinds = list.GroupBy(r => r.Kind).OrderByDescending(g => g.Count())
            .Select(g => new FacetDto(DtoMapping.KindName(g.Key), QueryInterpreter.KindLabel(g.Key), g.Count())).ToList();
        var years = list.GroupBy(r => DateTimeOffset.FromUnixTimeMilliseconds(r.TakenMs ?? r.MtimeMs).LocalDateTime.Year)
            .OrderByDescending(g => g.Key).Take(12)
            .Select(g => new FacetDto(g.Key.ToString(CultureInfo.InvariantCulture), g.Key.ToString(CultureInfo.InvariantCulture), g.Count())).ToList();
        var exts = list.Where(r => r.Ext.Length > 0).GroupBy(r => r.Ext).OrderByDescending(g => g.Count()).Take(8)
            .Select(g => new FacetDto(g.Key, "." + g.Key, g.Count())).ToList();
        return new FacetsDto(kinds, years, exts);
    }

    private ResultDto BuildResult(FusedHit hit, ItemRow row, QueryPlan plan)
    {
        var reasons = new List<ReasonDto>();
        SnippetDto? snippet = null;
        var needles = plan.Terms.Concat(plan.Phrases).ToList();
        if (hit.ByChannel.ContainsKey(Channel.Name))
        {
            reasons.Add(new ReasonDto("name", "Name"));
        }

        if (hit.ByChannel.TryGetValue(Channel.Text, out var t) && t.Evidence is { } chunkId)
        {
            var chunk = _catalog.GetChunk(chunkId);
            if (chunk is { } c)
            {
                var s = Snippets.Build(c.Text, needles);
                var source = SourceName(c.Source);
                snippet = new SnippetDto(s.Text, s.Highlights.Select(h => new SpanDto(h.Start, h.Length)).ToList(), c.Page, source);
                reasons.Add(new ReasonDto(source == "text" ? "content" : source, source switch { "ocr" => "Text in image", "caption" => "Description", _ => "Contents" }));
            }
        }

        if (hit.ByChannel.TryGetValue(Channel.Visual, out var v))
        {
            reasons.Add(new ReasonDto("visual", "Looks like it", Math.Round(v.Score, 4)));
        }

        if (hit.ByChannel.TryGetValue(Channel.Meaning, out var m))
        {
            reasons.Add(new ReasonDto("meaning", "Related meaning", Math.Round(m.Score, 3)));
            if (snippet is null && m.Evidence is { } mc && _catalog.GetChunk(mc) is { } chunk)
            {
                var s = Snippets.Build(chunk.Text, needles);
                snippet = new SnippetDto(s.Text, s.Highlights.Select(h => new SpanDto(h.Start, h.Length)).ToList(), chunk.Page, SourceName(chunk.Source));
            }
        }

        return row.ToDto(hit.Score, reasons, snippet);
    }

    private static string SourceName(int source) => (ChunkSource)source switch
    {
        ChunkSource.Ocr => "ocr",
        ChunkSource.Caption => "caption",
        ChunkSource.Title => "title",
        _ => "text",
    };

    // ------------------------------------------------------------------ similar / by image

    public SearchResponse Similar(long itemId, int limit)
    {
        var sw = Stopwatch.StartNew();
        var plan = new QueryPlan { Raw = string.Empty };
        var row = _catalog.GetItem(itemId);
        if (row is null)
        {
            return Empty(plan, sw);
        }

        List<(long Id, double Score)> hits = [];
        if (row.Kind == ItemKind.Image && _semantic.Images?.Get(itemId) is { } vec)
        {
            hits = _semantic.Images.Search(vec, limit + 1).Where(h => h.ItemId != itemId).Select(h => (h.ItemId, (double)h.Score)).ToList();
        }
        else if (_semantic.Chunks is { } chunks)
        {
            var first = _catalog.Db.Read(c =>
            {
                using var cmd = c.Cmd("SELECT chunk_id FROM vec_chunk WHERE item_id=@i ORDER BY chunk_id LIMIT 1").P("@i", itemId);
                return cmd.ExecuteScalar() as long?;
            });
            if (first is { } chunkId && chunks.Get(chunkId) is { } cv)
            {
                hits = chunks.Search(cv, limit * 4).Where(h => h.ItemId != itemId).GroupBy(h => h.ItemId)
                    .Select(g => (g.Key, (double)g.Max(x => x.Score))).OrderByDescending(x => x.Item2).Take(limit).ToList();
            }
        }

        return FromVectorHits(plan, hits, "similar", sw);
    }

    public async Task<SearchResponse> ByImageAsync(Stream image, int limit, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var plan = new QueryPlan { Raw = string.Empty };
        if (!_images.IsReady || _semantic.Images is null)
        {
            return Empty(plan, sw, "image-ai-missing");
        }

        var decoded = await _decoder.DecodeAsync(image, new ImageDecodeRequest(ThumbnailMaxSide: 0), ct).ConfigureAwait(false);
        var vec = _images.EmbedImages([decoded.ModelInput!.Bgra])[0];
        var hits = _semantic.Images.Search(vec, limit).Select(h => (h.ItemId, (double)h.Score)).ToList();
        return FromVectorHits(plan, hits, "similar", sw);
    }

    private SearchResponse FromVectorHits(QueryPlan plan, List<(long Id, double Score)> hits, string reason, Stopwatch sw)
    {
        var rows = _catalog.GetItems(hits.Select(h => h.Id));
        var results = hits.Where(h => rows.ContainsKey(h.Id))
            .Select(h => rows[h.Id].ToDto(h.Score, [new ReasonDto(reason, "Similar", Math.Round(h.Score, 3))], null)).ToList();
        return new SearchResponse(plan.ToDto(), results, results.Count, 0, Facets(results.Select(r => rows[r.Id])), sw.ElapsedMilliseconds, [], false);
    }

    private static SearchResponse Empty(QueryPlan plan, Stopwatch sw, string? notice = null) =>
        new(plan.ToDto(), [], 0, 0, new FacetsDto([], [], []), sw.ElapsedMilliseconds, notice is null ? [] : [notice], false);

    // ------------------------------------------------------------------ overrides

    private static QueryPlan ApplyOverrides(QueryPlan plan, SearchRequest req)
    {
        var drop = (req.Drop ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var kinds = drop.Contains("kind") ? new HashSet<ItemKind>() : new HashSet<ItemKind>(plan.Kinds);
        var exts = drop.Contains("extension") ? new HashSet<string>(StringComparer.Ordinal) : new HashSet<string>(plan.Extensions, StringComparer.Ordinal);
        var date = drop.Contains("date") ? null : plan.Date;
        var folder = drop.Contains("folder") ? null : plan.Folder;
        var semantic = drop.Contains("semantic") ? null : plan.SemanticText;
        var sort = drop.Contains("sort") ? SortOrder.Relevance : plan.Sort;

        if (!string.IsNullOrWhiteSpace(req.Kind) && req.Kind != "all")
        {
            kinds.Clear();
            foreach (var k in req.Kind.Split(',', StringSplitOptions.RemoveEmptyEntries))
            {
                if (Enum.TryParse<ItemKind>(k, true, out var kind))
                {
                    kinds.Add(kind);
                }
            }
        }

        if (!string.IsNullOrWhiteSpace(req.Ext))
        {
            exts.Clear();
            foreach (var e in req.Ext.Split(',', StringSplitOptions.RemoveEmptyEntries))
            {
                exts.Add(FileKinds.Normalize(e));
            }
        }

        if (!string.IsNullOrWhiteSpace(req.Date) && int.TryParse(req.Date, NumberStyles.None, CultureInfo.InvariantCulture, out var year) && year is > 1970 and < 2100)
        {
            date = new DateRange(new DateOnly(year, 1, 1), new DateOnly(year, 12, 31));
        }

        if (!string.IsNullOrWhiteSpace(req.Folder))
        {
            folder = req.Folder;
        }

        if (!string.IsNullOrWhiteSpace(req.Sort) && Enum.TryParse<SortOrder>(req.Sort, true, out var s))
        {
            sort = s;
        }

        var chips = plan.Chips.Where(c => !drop.Contains(c.Type.ToString())).ToList();
        if (!string.IsNullOrWhiteSpace(req.Kind) || !string.IsNullOrWhiteSpace(req.Date) || !string.IsNullOrWhiteSpace(req.Ext))
        {
            // Facet selections are shown by the UI itself, keep the interpreted chips for the rest.
            chips = chips.Where(c => !(c.Type == ChipType.Kind && !string.IsNullOrWhiteSpace(req.Kind))
                                     && !(c.Type == ChipType.Date && !string.IsNullOrWhiteSpace(req.Date))
                                     && !(c.Type == ChipType.Extension && !string.IsNullOrWhiteSpace(req.Ext))).ToList();
        }

        return plan with
        {
            Kinds = kinds,
            Extensions = exts,
            Date = date,
            Folder = folder,
            SemanticText = semantic,
            Sort = sort,
            Chips = chips,
        };
    }

    private static string CacheKey(QueryPlan p) => string.Join('|',
        string.Join(',', p.Terms), string.Join(',', p.Phrases), string.Join(',', p.Excluded), string.Join(',', p.Kinds.Order()),
        string.Join(',', p.Extensions.Order(StringComparer.Ordinal)), p.Date?.From, p.Date?.To, p.Folder, p.MinSize, p.MaxSize, p.SemanticText, p.Sort, p.IsNatural);
}
