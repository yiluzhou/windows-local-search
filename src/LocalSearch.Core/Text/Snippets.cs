namespace LocalSearch.Core.Text;

/// <summary>A highlight range inside a snippet (UTF-16 offsets).</summary>
public readonly record struct Span(int Start, int Length);

public sealed record Snippet(string Text, IReadOnlyList<Span> Highlights);

/// <summary>Builds short, highlighted excerpts from original (un-normalized) text. Never emits markup.</summary>
public static class Snippets
{
    public static Snippet Build(string text, IReadOnlyList<string> needles, int maxLength = 220)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(needles);
        if (text.Length == 0)
        {
            return new Snippet(string.Empty, []);
        }

        var folded = TextNormalizer.Fold(text);
        // Folding can change length for some characters; fall back to plain lowercase then.
        if (folded.Length != text.Length)
        {
            folded = text.ToLowerInvariant();
        }

        var hits = new List<Span>();
        foreach (var raw in needles.Select(n => TextNormalizer.Fold(n.Trim())).Where(n => n.Length > 0).Distinct())
        {
            var idx = 0;
            while (idx < folded.Length && hits.Count < 200)
            {
                var found = folded.IndexOf(raw, idx, StringComparison.Ordinal);
                if (found < 0)
                {
                    break;
                }

                // For Latin terms prefer word starts (prefix semantics).
                var atWordStart = found == 0 || !char.IsLetterOrDigit(folded[found - 1]) || TextNormalizer.IsCjk(raw[0]);
                if (atWordStart)
                {
                    hits.Add(new Span(found, raw.Length));
                }

                idx = found + Math.Max(1, raw.Length);
            }
        }

        hits.Sort((a, b) => a.Start.CompareTo(b.Start));
        var start = 0;
        if (hits.Count > 0)
        {
            // Choose the window that covers the most distinct hits.
            var bestCount = -1;
            for (var i = 0; i < hits.Count; i++)
            {
                var windowStart = Math.Max(0, hits[i].Start - 40);
                var count = hits.Count(h => h.Start >= windowStart && h.Start + h.Length <= windowStart + maxLength);
                if (count > bestCount)
                {
                    bestCount = count;
                    start = windowStart;
                }
            }

            // Snap to a word boundary.
            while (start > 0 && start > hits[0].Start - 60 && !char.IsWhiteSpace(text[start - 1]))
            {
                start--;
            }
        }

        var end = Math.Min(text.Length, start + maxLength);
        var excerpt = text[start..end];
        var prefix = start > 0 ? "…" : string.Empty;
        var suffix = end < text.Length ? "…" : string.Empty;
        var clean = Collapse(prefix + excerpt + suffix, out var map);
        var spans = new List<Span>();
        foreach (var h in hits)
        {
            var s = h.Start - start + prefix.Length;
            var e = s + h.Length;
            if (s < 0 || e > prefix.Length + excerpt.Length)
            {
                continue;
            }

            var ns = map[s];
            var ne = map[e];
            if (ne > ns && (spans.Count == 0 || ns >= spans[^1].Start + spans[^1].Length))
            {
                spans.Add(new Span(ns, ne - ns));
            }
        }

        return new Snippet(clean, spans);
    }

    /// <summary>Collapses whitespace runs to single spaces; map[i] gives the new offset of old offset i.</summary>
    private static string Collapse(string s, out int[] map)
    {
        map = new int[s.Length + 1];
        var sb = new System.Text.StringBuilder(s.Length);
        var prevSpace = false;
        for (var i = 0; i < s.Length; i++)
        {
            map[i] = sb.Length;
            var c = s[i];
            if (char.IsWhiteSpace(c) || char.IsControl(c))
            {
                if (!prevSpace)
                {
                    sb.Append(' ');
                }

                prevSpace = true;
            }
            else
            {
                sb.Append(c);
                prevSpace = false;
            }
        }

        map[s.Length] = sb.Length;
        return sb.ToString();
    }
}
