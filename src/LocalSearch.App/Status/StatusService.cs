using LocalSearch.AI.Models;
using LocalSearch.Core;
using LocalSearch.Core.Model;
using LocalSearch.Indexing.Pipeline;
using LocalSearch.Platform.Windows.Ocr;
using LocalSearch.Storage;

namespace LocalSearch.App.Status;

public sealed record StageDto(long Pending, long Done, long Failed);

public sealed record ModelDto(string Id, string Purpose, string Name, string Description, string License, long TotalBytes, string State, long DownloadedBytes, string? Error);

public sealed record RootDto(long Id, string Path, string Label, bool Enabled, long? LastScan, IReadOnlyList<string> Excludes, bool Exists);

public sealed record AiDto(bool ImageSearch, bool DocumentSearch, bool Ocr, IReadOnlyList<string> OcrLanguages, bool Captions, bool Planner);

public sealed record StatusDto(
    IndexerActivity Indexing,
    long Items,
    long Folders,
    long Bytes,
    IReadOnlyDictionary<string, long> ByKind,
    IReadOnlyDictionary<string, StageDto> Stages,
    long ImageVectors,
    long ChunkVectors,
    IReadOnlyList<ModelDto> Models,
    IReadOnlyList<RootDto> Roots,
    AiDto Ai,
    string Version,
    string? UpdateReady);

/// <summary>Builds the status snapshot shown on the Indexing page and streamed over SSE.</summary>
public sealed class StatusService
{
    private readonly Catalog _catalog;
    private readonly Indexer _indexer;
    private readonly ModelManager _models;
    private readonly IImageEmbedder _images;
    private readonly ITextEmbedder _texts;
    private readonly WinRtOcrEngine _ocr;
    private readonly SettingsStore _settings;
    private readonly AppRuntime _runtime;
    private readonly Func<bool> _captionsReady;
    private readonly Func<bool> _plannerReady;
    private readonly Func<string?> _updateReady;
    private readonly Lock _gate = new();
    private (DateTimeOffset At, CatalogStats Stats)? _stats;

    public StatusService(Catalog catalog, Indexer indexer, ModelManager models, IImageEmbedder images, ITextEmbedder texts, WinRtOcrEngine ocr,
        SettingsStore settings, AppRuntime runtime, Func<bool> captionsReady, Func<bool> plannerReady, Func<string?> updateReady)
    {
        _catalog = catalog;
        _indexer = indexer;
        _models = models;
        _images = images;
        _texts = texts;
        _ocr = ocr;
        _settings = settings;
        _runtime = runtime;
        _captionsReady = captionsReady;
        _plannerReady = plannerReady;
        _updateReady = updateReady;
    }

    public StatusDto Snapshot()
    {
        CatalogStats stats;
        lock (_gate)
        {
            if (_stats is null || DateTimeOffset.UtcNow - _stats.Value.At > TimeSpan.FromSeconds(2))
            {
                _stats = (DateTimeOffset.UtcNow, _catalog.Stats());
            }

            stats = _stats.Value.Stats;
        }

        var s = _settings.Current;
        return new StatusDto(
            _indexer.Activity,
            stats.Items,
            stats.Folders,
            stats.TotalBytes,
            stats.ByKind.ToDictionary(p => p.Key.ToString().ToLowerInvariant(), p => p.Value),
            stats.Stages.ToDictionary(p => p.Key, p => new StageDto(p.Value.Pending, p.Value.Done, p.Value.Failed)),
            stats.ImageVectors,
            stats.ChunkVectors,
            _models.StatusAll().Select(ToDto).ToList(),
            Roots(),
            new AiDto(_images.IsReady, _texts.IsReady, _ocr.IsReady && s.OcrEnabled, _ocr.Languages, s.CaptionsEnabled && _captionsReady(), s.PlannerEnabled && _plannerReady()),
            _runtime.Version,
            _updateReady());
    }

    public IReadOnlyList<RootDto> Roots() =>
        _catalog.GetRoots().Select(r => new RootDto(r.Id, r.Path, r.Label, r.Enabled, r.LastScanMs, r.Excludes, Directory.Exists(r.Path))).ToList();

    public static ModelDto ToDto(ModelStatus m) => new(
        m.Pack.Id, m.Pack.Purpose.ToString(), m.Pack.Name, m.Pack.Description, m.Pack.License, m.Pack.TotalBytes,
        m.State.ToString().ToLowerInvariant(), m.DownloadedBytes, m.Error);

    public static string KindName(ItemKind k) => k.ToString().ToLowerInvariant();
}
