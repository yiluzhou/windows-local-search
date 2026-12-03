namespace LocalSearch.Core.Model;

public sealed record RootInfo(
    long Id,
    string Path,
    string Label,
    bool Enabled,
    long AddedMs,
    long? LastScanMs,
    IReadOnlyList<string> Excludes);

/// <summary>A file system entry discovered by the crawler or watcher.</summary>
public sealed record DiscoveredEntry(
    string Path,
    string Dir,
    string Name,
    string Ext,
    bool IsDir,
    long Size,
    long MtimeMs,
    long CtimeMs);

/// <summary>A row of the catalog as used by search results.</summary>
public sealed record ItemRow(
    long Id,
    long RootId,
    string Path,
    string Dir,
    string Name,
    string Ext,
    ItemKind Kind,
    bool IsDir,
    long Size,
    long MtimeMs,
    long? TakenMs,
    int? Width,
    int? Height,
    bool HasThumb);

/// <summary>Work item for an indexing stage: identity plus the revision it was read at.</summary>
public sealed record StageWork(long Id, string Path, string Ext, ItemKind Kind, long Size, long Revision, string? ContentKey);

public enum ChunkSource
{
    Body = 0,
    Ocr = 1,
    Caption = 2,
    Title = 3,
}

public sealed record TextChunk(ChunkSource Source, int? Page, int Ord, string Text);

public sealed record ImageFacts(
    int? Width,
    int? Height,
    long? TakenMs,
    string? Camera,
    string? Lens,
    double? Latitude,
    double? Longitude,
    int? Orientation);

public sealed record DocFacts(string? Title, string? Author, int? Pages);
