using System.Globalization;
using System.Text;

namespace LocalSearch.Core.Text;

/// <summary>
/// Text normalization shared by indexing and querying so FTS5 (unicode61 tokenizer) matches
/// Chinese/Japanese/Korean: runs of CJK characters are rewritten as space-separated overlapping
/// bigrams ("合同文件" → "合同 同文 文件"); single CJK characters stay as unigrams.
/// </summary>
public static class TextNormalizer
{
    public static bool IsCjk(char c) =>
        (c >= '一' && c <= '鿿') ||   // CJK unified
        (c >= '㐀' && c <= '䶿') ||   // ext A
        (c >= '぀' && c <= 'ヿ') ||   // hiragana/katakana
        (c >= '가' && c <= '힯') ||   // hangul
        (c >= '豈' && c <= '﫿');     // compatibility

    public static bool ContainsCjk(string s)
    {
        foreach (var c in s)
        {
            if (IsCjk(c))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Normalizes document text for the FTS index.</summary>
    public static string ForIndex(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        var sb = new StringBuilder(text.Length + 16);
        var i = 0;
        while (i < text.Length)
        {
            if (!IsCjk(text[i]))
            {
                sb.Append(text[i]);
                i++;
                continue;
            }

            var start = i;
            while (i < text.Length && IsCjk(text[i]))
            {
                i++;
            }

            AppendCjkRun(sb, text.AsSpan(start, i - start));
        }

        return sb.ToString();
    }

    private static void AppendCjkRun(StringBuilder sb, ReadOnlySpan<char> run)
    {
        sb.Append(' ');
        if (run.Length == 1)
        {
            sb.Append(run[0]).Append(' ');
            return;
        }

        for (var j = 0; j + 1 < run.Length; j++)
        {
            sb.Append(run[j]).Append(run[j + 1]).Append(' ');
        }
    }

    /// <summary>
    /// Builds a safe FTS5 MATCH expression from user terms. Every term is quoted (no user syntax
    /// reaches FTS5). Latin terms get prefix matching; CJK terms become bigram phrases.
    /// Returns null when nothing searchable remains.
    /// </summary>
    public static string? BuildMatchExpression(IEnumerable<string> terms, IEnumerable<string> phrases, bool any = false)
    {
        var parts = new List<string>();
        foreach (var raw in terms)
        {
            var p = TermToFts(raw, prefix: true);
            if (p is not null)
            {
                parts.Add(p);
            }
        }

        foreach (var raw in phrases)
        {
            var p = TermToFts(raw, prefix: false);
            if (p is not null)
            {
                parts.Add(p);
            }
        }

        if (parts.Count == 0)
        {
            return null;
        }

        return string.Join(any ? " OR " : " AND ", parts);
    }

    private static string? TermToFts(string raw, bool prefix)
    {
        var tokens = Tokenize(raw);
        if (tokens.Count == 0)
        {
            return null;
        }

        // A multi-token term (e.g. "café-crème" or a CJK run) is matched as a phrase.
        var phrase = string.Join(' ', tokens.Select(Quote));
        var isCjkOnly = tokens.TrueForAll(t => t.Length > 0 && IsCjk(t[0]));
        if (tokens.Count == 1)
        {
            var t = Quote(tokens[0]);
            return prefix && !isCjkOnly && tokens[0].Length >= 2 ? t + "*" : t;
        }

        return prefix && !isCjkOnly ? $"NEAR({phrase}, 2)" : phrase.Length > 0 ? "(" + string.Join(" + ", tokens.Select(Quote)) + ")" : null;
    }

    /// <summary>Splits text into the same tokens FTS5 unicode61 sees (letters/digits), with CJK as bigrams.</summary>
    public static List<string> Tokenize(string text)
    {
        var normalized = ForIndex(text.ToLowerInvariant());
        var result = new List<string>();
        var sb = new StringBuilder();
        foreach (var c in normalized)
        {
            var cat = CharUnicodeInfo.GetUnicodeCategory(c);
            var isWord = char.IsLetterOrDigit(c) || cat == UnicodeCategory.NonSpacingMark;
            if (isWord)
            {
                sb.Append(c);
            }
            else if (sb.Length > 0)
            {
                result.Add(sb.ToString());
                sb.Clear();
            }
        }

        if (sb.Length > 0)
        {
            result.Add(sb.ToString());
        }

        return result;
    }

    private static string Quote(string token) => "\"" + token.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";

    /// <summary>Removes diacritics and lowercases, for highlight matching in snippets.</summary>
    public static string Fold(string s)
    {
        var d = s.ToLowerInvariant().Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(d.Length);
        foreach (var c in d)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
            {
                sb.Append(c);
            }
        }

        return sb.ToString().Normalize(NormalizationForm.FormC);
    }
}
