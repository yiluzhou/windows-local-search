using System.Text;
using LocalSearch.Core.Model;

namespace LocalSearch.Indexing.Extract;

/// <summary>Splits text into ~1000-character chunks at paragraph/sentence boundaries.</summary>
public sealed class Chunker
{
    public const int TargetSize = 1000;
    public const int MaxChunks = 2000;
    public const int MaxTotalChars = 2_000_000;

    private readonly List<TextChunk> _chunks = [];
    private readonly ChunkSource _source;
    private int _total;

    public Chunker(ChunkSource source = ChunkSource.Body)
    {
        _source = source;
    }

    public bool Full => _chunks.Count >= MaxChunks || _total >= MaxTotalChars;

    public IReadOnlyList<TextChunk> Chunks => _chunks;

    public bool Truncated { get; private set; }

    /// <summary>Adds the text of one logical unit (a page, a slide, a sheet, or a whole file).</summary>
    public void Add(string? text, int? page = null)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return;
        }

        if (Full)
        {
            Truncated = true;
            return;
        }

        var sb = new StringBuilder();
        foreach (var para in SplitParagraphs(text))
        {
            if (sb.Length > 0 && sb.Length + para.Length > TargetSize)
            {
                Emit(sb.ToString(), page);
                sb.Clear();
                if (Full)
                {
                    Truncated = true;
                    return;
                }
            }

            if (para.Length > TargetSize * 2)
            {
                // Very long paragraph: hard-split at sentence or whitespace boundaries.
                var start = 0;
                while (start < para.Length)
                {
                    var len = Math.Min(TargetSize, para.Length - start);
                    var end = start + len;
                    if (end < para.Length)
                    {
                        var cut = para.LastIndexOfAny(['.', '。', '!', '?', '；', ';', '\n', ' '], end - 1, Math.Min(len, 300));
                        if (cut > start)
                        {
                            end = cut + 1;
                        }
                    }

                    Emit(para[start..end], page);
                    start = end;
                    if (Full)
                    {
                        Truncated = true;
                        return;
                    }
                }

                continue;
            }

            if (sb.Length > 0)
            {
                sb.Append('\n');
            }

            sb.Append(para);
        }

        if (sb.Length > 0)
        {
            Emit(sb.ToString(), page);
        }
    }

    private void Emit(string text, int? page)
    {
        var t = text.Trim();
        if (t.Length == 0)
        {
            return;
        }

        _chunks.Add(new TextChunk(_source, page, _chunks.Count, t));
        _total += t.Length;
    }

    private static IEnumerable<string> SplitParagraphs(string text)
    {
        var start = 0;
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == '\n' && (i + 1 < text.Length && (text[i + 1] == '\n' || text[i + 1] == '\r')))
            {
                var p = text[start..i].Trim();
                if (p.Length > 0)
                {
                    yield return p;
                }

                start = i + 1;
            }
        }

        var last = text[start..].Trim();
        if (last.Length > 0)
        {
            yield return last;
        }
    }
}
