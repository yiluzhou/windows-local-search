using LocalSearch.Core.Model;
using LocalSearch.Core.Query;

namespace LocalSearch.App.Search;

public sealed record SpanDto(int Start, int Length);

public sealed record SnippetDto(string Text, IReadOnlyList<SpanDto> Highlights, int? Page, string Source);

public sealed record ReasonDto(string Type, string Label, double? Score = null);

public sealed record ResultDto(
    long Id,
    string Name,
    string Folder,
    string Kind,
    string Ext,
    long Size,
    long Modified,
    long? Taken,
    int? Width,
    int? Height,
    bool HasThumb,
    double Score,
    IReadOnlyList<ReasonDto> Reasons,
    SnippetDto? Snippet);

public sealed record ChipDto(string Type, string Label, string? Value);

public sealed record PlanDto(
    string Raw,
    IReadOnlyList<ChipDto> Chips,
    IReadOnlyList<string> Terms,
    string? Semantic,
    IReadOnlyList<string> Kinds,
    bool IsNatural,
    double Confidence,
    string Source,
    string? Sort);

public sealed record FacetDto(string Key, string Label, long Count);

public sealed record FacetsDto(IReadOnlyList<FacetDto> Kinds, IReadOnlyList<FacetDto> Years, IReadOnlyList<FacetDto> Extensions);

public sealed record SearchResponse(
    PlanDto Plan,
    IReadOnlyList<ResultDto> Results,
    int Total,
    int Offset,
    FacetsDto Facets,
    long TookMs,
    IReadOnlyList<string> Notices,
    bool CanRefine);

public static class DtoMapping
{
    public static string KindName(ItemKind k) => k.ToString().ToLowerInvariant();

    public static PlanDto ToDto(this QueryPlan p) => new(
        p.Raw,
        p.Chips.Select(c => new ChipDto(c.Type.ToString().ToLowerInvariant(), c.Label, c.Value)).ToList(),
        p.Terms,
        p.SemanticText,
        p.Kinds.Select(KindName).ToList(),
        p.IsNatural,
        p.Confidence,
        p.Source,
        p.Sort == SortOrder.Relevance ? null : p.Sort.ToString().ToLowerInvariant());

    public static ResultDto ToDto(this ItemRow r, double score, IReadOnlyList<ReasonDto> reasons, SnippetDto? snippet) => new(
        r.Id,
        r.Name,
        r.Dir,
        KindName(r.Kind),
        r.Ext,
        r.Size,
        r.MtimeMs,
        r.TakenMs,
        r.Width,
        r.Height,
        r.HasThumb,
        Math.Round(score, 5),
        reasons,
        snippet);
}
