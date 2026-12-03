using System.Globalization;
using System.Text.Json;
using LocalSearch.Core.Model;
using LocalSearch.Core.Query;

namespace LocalSearch.AI.Llm;

/// <summary>Validates the planner's JSON (untrusted model output) and merges it into a <see cref="QueryPlan"/>.</summary>
public static partial class PlanJson
{
    public static QueryPlan? Merge(string json, QueryPlan rules)
    {
        ArgumentNullException.ThrowIfNull(rules);
        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(json);
        }
        catch (JsonException)
        {
            return null;
        }

        using (doc)
        {
            var r = doc.RootElement;
            if (r.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            string Str(string name, int max) => r.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? Trim(v.GetString(), max) : string.Empty;
            List<string> Arr(string name, int max) => r.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Array
                ? v.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => Trim(x.GetString(), 60)).Where(x => x.Length > 0).Take(max).ToList()
                : [];

            var kinds = Str("intent", 20) switch
            {
                "image" => new HashSet<ItemKind> { ItemKind.Image },
                "video" => new HashSet<ItemKind> { ItemKind.Video },
                "audio" => new HashSet<ItemKind> { ItemKind.Audio },
                "code" => new HashSet<ItemKind> { ItemKind.Code },
                "document" => new HashSet<ItemKind> { ItemKind.Document, ItemKind.Spreadsheet, ItemKind.Presentation },
                _ => new HashSet<ItemKind>(rules.Kinds),
            };
            var exts = Arr("file_types", 10).Select(FileKinds.Normalize).Where(e => e.All(char.IsLetterOrDigit) && e.Length <= 5).ToHashSet(StringComparer.Ordinal);
            if (exts.Count > 0)
            {
                kinds.Clear(); // extensions are more specific than the intent
            }

            var from = ParseDate(Str("date_from", 10));
            var to = ParseDate(Str("date_to", 10));
            if (from is { } f && to is { } t && f > t)
            {
                (from, to) = (to, from);
            }

            var semantic = LeadIn().Replace(Str("semantic", 200), string.Empty).Trim();
            var keywords = Arr("keywords", 8);
            var folder = Str("folder_hint", 80);
            var sort = Str("sort", 20) switch
            {
                "newest" => SortOrder.Newest,
                "oldest" => SortOrder.Oldest,
                "largest" => SortOrder.Largest,
                _ => SortOrder.Relevance,
            };

            var plan = rules with
            {
                Kinds = kinds,
                Extensions = exts.Count > 0 ? exts : rules.Extensions,
                Date = from is null && to is null ? null : new DateRange(from, to),
                Folder = folder.Length > 0 ? folder : rules.Folder,
                SemanticText = semantic.Length > 0 ? semantic : rules.SemanticText,
                Terms = keywords.Count > 0 ? keywords.Select(k => k.ToLowerInvariant()).ToList() : rules.Terms,
                Sort = sort,
                IsNatural = true,
                Confidence = 0.95,
                Source = "llm",
            };
            return plan with { Chips = QueryInterpreter.ChipsFor(plan) };
        }
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"^(?:an? )?(?:photos?|pictures?|images?|screenshots?|files?|documents?) (?:of|showing|with|about) ", System.Text.RegularExpressions.RegexOptions.IgnoreCase)]
    private static partial System.Text.RegularExpressions.Regex LeadIn();

    private static DateOnly? ParseDate(string s) =>
        DateOnly.TryParseExact(s, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) && d.Year is > 1900 and < 2200 ? d : null;

    private static string Trim(string? s, int max)
    {
        s = (s ?? string.Empty).Trim();
        return s.Length > max ? s[..max] : s;
    }
}
