using LocalSearch.Core.Model;

namespace LocalSearch.Core.Query;

public enum SortOrder
{
    Relevance = 0,
    Newest,
    Oldest,
    Largest,
    Name,
}

public enum ChipType
{
    Kind,
    Extension,
    Date,
    Folder,
    Size,
    Sort,
    Semantic,
    Exclude,
}

/// <summary>One visible piece of the interpretation shown under the search box.</summary>
public sealed record PlanChip(ChipType Type, string Label, string? Value = null);

/// <summary>Inclusive local-date range; either end may be open.</summary>
public sealed record DateRange(DateOnly? From, DateOnly? To)
{
    public long? FromUnixMs => From?.ToDateTime(TimeOnly.MinValue, DateTimeKind.Local).ToUniversalTime() is { } d
        ? new DateTimeOffset(d).ToUnixTimeMilliseconds() : null;

    public long? ToUnixMsExclusive => To?.AddDays(1).ToDateTime(TimeOnly.MinValue, DateTimeKind.Local).ToUniversalTime() is { } d
        ? new DateTimeOffset(d).ToUnixTimeMilliseconds() : null;

    public string Describe()
    {
        if (From is { } f && To is { } t)
        {
            if (f.Day == 1 && f.Month == 1 && t.Month == 12 && t.Day == 31 && f.Year == t.Year)
            {
                return f.Year.ToString(System.Globalization.CultureInfo.InvariantCulture);
            }

            if (f.Day == 1 && t == f.AddMonths(1).AddDays(-1))
            {
                return f.ToString("MMM yyyy", System.Globalization.CultureInfo.InvariantCulture);
            }

            return f == t ? f.ToString("MMM d, yyyy", System.Globalization.CultureInfo.InvariantCulture)
                : $"{f.ToString("MMM d, yyyy", System.Globalization.CultureInfo.InvariantCulture)} – {t.ToString("MMM d, yyyy", System.Globalization.CultureInfo.InvariantCulture)}";
        }

        if (From is { } from)
        {
            return $"after {from.ToString("MMM d, yyyy", System.Globalization.CultureInfo.InvariantCulture)}";
        }

        return To is { } to ? $"before {to.ToString("MMM d, yyyy", System.Globalization.CultureInfo.InvariantCulture)}" : "any time";
    }
}

/// <summary>
/// The structured meaning of a search request. Produced by the rule interpreter (instant) and
/// optionally refined by the local LLM planner. Filters are hard constraints; terms and semantic
/// text feed the ranking channels.
/// </summary>
public sealed record QueryPlan
{
    public required string Raw { get; init; }

    /// <summary>Words that should match file names, paths or text (AND semantics, prefix allowed).</summary>
    public IReadOnlyList<string> Terms { get; init; } = [];

    public IReadOnlyList<string> Phrases { get; init; } = [];

    public IReadOnlyList<string> Excluded { get; init; } = [];

    public IReadOnlySet<ItemKind> Kinds { get; init; } = new HashSet<ItemKind>();

    public IReadOnlySet<string> Extensions { get; init; } = new HashSet<string>(StringComparer.Ordinal);

    public DateRange? Date { get; init; }

    public string? Folder { get; init; }

    public long? MinSize { get; init; }

    public long? MaxSize { get; init; }

    /// <summary>Description for semantic (AI) channels; null when the query is purely lexical.</summary>
    public string? SemanticText { get; init; }

    public SortOrder Sort { get; init; }

    /// <summary>True when the request reads like a description rather than a file name.</summary>
    public bool IsNatural { get; init; }

    /// <summary>0..1, how sure the rule interpreter is; low values trigger the LLM planner.</summary>
    public double Confidence { get; init; } = 1.0;

    public string Source { get; init; } = "rules";

    public IReadOnlyList<PlanChip> Chips { get; init; } = [];

    public bool HasLexical => Terms.Count > 0 || Phrases.Count > 0;

    public bool IsEmpty => !HasLexical && string.IsNullOrWhiteSpace(SemanticText) && Kinds.Count == 0
        && Extensions.Count == 0 && Date is null && Folder is null && MinSize is null && MaxSize is null;
}
