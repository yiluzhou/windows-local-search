using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using DocumentFormat.OpenXml.Packaging;
using LocalSearch.Core.Model;
using UglyToad.PdfPig;
using A = DocumentFormat.OpenXml.Drawing;
using S = DocumentFormat.OpenXml.Spreadsheet;
using W = DocumentFormat.OpenXml.Wordprocessing;

namespace LocalSearch.Indexing.Extract;

public sealed record ExtractionResult(IReadOnlyList<TextChunk> Chunks, DocFacts? Facts, bool Truncated, IReadOnlyList<int> PagesWithoutText);

/// <summary>
/// Read-only text extraction. Never executes macros, scripts, formulas or external relationships:
/// OpenXml is opened read-only and only text runs / cached values are read.
/// </summary>
public static partial class ContentExtractor
{
    public const int MaxPdfPages = 600;

    static ContentExtractor()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    public static ExtractionResult Extract(ContentHandler handler, byte[] data, CancellationToken ct) => handler switch
    {
        ContentHandler.Pdf => Pdf(data, ct),
        ContentHandler.Docx => Docx(data, ct),
        ContentHandler.Pptx => Pptx(data, ct),
        ContentHandler.Xlsx => Xlsx(data, ct),
        ContentHandler.Html => Html(data),
        ContentHandler.PlainText => PlainText(data),
        _ => new ExtractionResult([], null, false, []),
    };

    private static ExtractionResult Pdf(byte[] data, CancellationToken ct)
    {
        var chunker = new Chunker();
        var empty = new List<int>();
        using var doc = PdfDocument.Open(data, new ParsingOptions { UseLenientParsing = true, SkipMissingFonts = true });
        var pages = doc.NumberOfPages;
        for (var p = 1; p <= Math.Min(pages, MaxPdfPages); p++)
        {
            ct.ThrowIfCancellationRequested();
            string text;
            try
            {
                var page = doc.GetPage(p);
                text = UglyToad.PdfPig.DocumentLayoutAnalysis.TextExtractor.ContentOrderTextExtractor.GetText(page);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                text = string.Empty;
            }

            if (string.IsNullOrWhiteSpace(text) || text.Count(char.IsLetterOrDigit) < 20)
            {
                empty.Add(p);
            }

            chunker.Add(text, p);
            if (chunker.Full)
            {
                break;
            }
        }

        string? title = null, author = null;
        try
        {
            title = NullIfBlank(doc.Information.Title);
            author = NullIfBlank(doc.Information.Author);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Broken info dictionaries are common; ignore.
        }

        return new ExtractionResult(chunker.Chunks, new DocFacts(title, author, pages), chunker.Truncated || pages > MaxPdfPages, empty);
    }

    private static ExtractionResult Docx(byte[] data, CancellationToken ct)
    {
        using var ms = new MemoryStream(data, writable: false);
        using var doc = WordprocessingDocument.Open(ms, false, new OpenSettings { AutoSave = false });
        var chunker = new Chunker();
        var body = doc.MainDocumentPart?.Document?.Body;
        if (body is not null)
        {
            var sb = new StringBuilder();
            foreach (var para in body.Descendants<W.Paragraph>())
            {
                ct.ThrowIfCancellationRequested();
                sb.Append(para.InnerText).Append("\n\n");
                if (sb.Length > 64_000)
                {
                    chunker.Add(sb.ToString());
                    sb.Clear();
                }
            }

            chunker.Add(sb.ToString());
        }

        var props = doc.PackageProperties;
        return new ExtractionResult(chunker.Chunks, new DocFacts(NullIfBlank(props.Title), NullIfBlank(props.Creator), null), chunker.Truncated, []);
    }

    private static ExtractionResult Pptx(byte[] data, CancellationToken ct)
    {
        using var ms = new MemoryStream(data, writable: false);
        using var doc = PresentationDocument.Open(ms, false, new OpenSettings { AutoSave = false });
        var chunker = new Chunker();
        var pres = doc.PresentationPart;
        var slideIds = pres?.Presentation?.SlideIdList?.Elements<DocumentFormat.OpenXml.Presentation.SlideId>().ToList() ?? [];
        var n = 0;
        foreach (var sid in slideIds)
        {
            ct.ThrowIfCancellationRequested();
            n++;
            if (sid.RelationshipId?.Value is not { } rel || pres!.GetPartById(rel) is not SlidePart slide)
            {
                continue;
            }

            var sb = new StringBuilder();
            foreach (var p in slide.Slide?.Descendants<A.Paragraph>() ?? [])
            {
                var t = string.Concat(p.Descendants<A.Text>().Select(x => x.Text));
                if (t.Length > 0)
                {
                    sb.Append(t).Append('\n');
                }
            }

            if (slide.NotesSlidePart?.NotesSlide is { } notes)
            {
                foreach (var p in notes.Descendants<A.Paragraph>())
                {
                    var t = string.Concat(p.Descendants<A.Text>().Select(x => x.Text));
                    if (t.Length > 0)
                    {
                        sb.Append(t).Append('\n');
                    }
                }
            }

            chunker.Add(sb.ToString(), n);
            if (chunker.Full)
            {
                break;
            }
        }

        var props = doc.PackageProperties;
        return new ExtractionResult(chunker.Chunks, new DocFacts(NullIfBlank(props.Title), NullIfBlank(props.Creator), slideIds.Count), chunker.Truncated, []);
    }

    private static ExtractionResult Xlsx(byte[] data, CancellationToken ct)
    {
        using var ms = new MemoryStream(data, writable: false);
        using var doc = SpreadsheetDocument.Open(ms, false, new OpenSettings { AutoSave = false });
        var chunker = new Chunker();
        var wb = doc.WorkbookPart;
        if (wb is null)
        {
            return new ExtractionResult([], null, false, []);
        }

        var shared = wb.SharedStringTablePart?.SharedStringTable?.Elements<S.SharedStringItem>().Select(s => s.InnerText).ToArray() ?? [];
        var sheets = wb.Workbook?.Sheets?.Elements<S.Sheet>().ToList() ?? [];
        var sheetNo = 0;
        const int maxCells = 200_000;
        var cells = 0;
        foreach (var sheet in sheets)
        {
            sheetNo++;
            if (sheet.Id?.Value is not { } rel || wb.GetPartById(rel) is not WorksheetPart part)
            {
                continue;
            }

            var sb = new StringBuilder();
            sb.Append(sheet.Name?.Value).Append('\n');
            using var reader = DocumentFormat.OpenXml.OpenXmlReader.Create(part);
            var rowHasText = false;
            while (reader.Read() && cells < maxCells)
            {
                ct.ThrowIfCancellationRequested();
                if (reader.ElementType == typeof(S.Row) && reader.IsEndElement && rowHasText)
                {
                    sb.Append('\n');
                    rowHasText = false;
                }

                if (reader.ElementType != typeof(S.Cell) || !reader.IsStartElement)
                {
                    continue;
                }

                var cell = (S.Cell)reader.LoadCurrentElement()!;
                cells++;
                var value = cell.CellValue?.Text ?? cell.InlineString?.InnerText;
                if (string.IsNullOrEmpty(value))
                {
                    continue;
                }

                if (cell.DataType?.Value == S.CellValues.SharedString && int.TryParse(value, out var idx) && idx >= 0 && idx < shared.Length)
                {
                    value = shared[idx];
                }

                sb.Append(value).Append(" \t");
                rowHasText = true;
                if (sb.Length > 64_000)
                {
                    chunker.Add(sb.ToString(), sheetNo);
                    sb.Clear();
                }
            }

            chunker.Add(sb.ToString(), sheetNo);
            if (chunker.Full || cells >= maxCells)
            {
                break;
            }
        }

        var props = doc.PackageProperties;
        return new ExtractionResult(chunker.Chunks, new DocFacts(NullIfBlank(props.Title), NullIfBlank(props.Creator), sheets.Count), chunker.Truncated || cells >= maxCells, []);
    }

    private static ExtractionResult Html(byte[] data)
    {
        var html = DecodeText(data);
        var title = TitleTag().Match(html) is { Success: true } m ? WebUtility.HtmlDecode(m.Groups[1].Value).Trim() : null;
        html = ScriptStyle().Replace(html, " ");
        html = BlockTags().Replace(html, "\n\n");
        html = AnyTag().Replace(html, " ");
        var text = WebUtility.HtmlDecode(html);
        var chunker = new Chunker();
        chunker.Add(text);
        return new ExtractionResult(chunker.Chunks, new DocFacts(NullIfBlank(title), null, null), chunker.Truncated, []);
    }

    private static ExtractionResult PlainText(byte[] data)
    {
        var text = DecodeText(data);
        if (LooksBinary(text))
        {
            return new ExtractionResult([], null, false, []);
        }

        var chunker = new Chunker();
        chunker.Add(text.Replace("\r\n", "\n", StringComparison.Ordinal));
        return new ExtractionResult(chunker.Chunks, null, chunker.Truncated, []);
    }

    /// <summary>BOM → strict UTF-8 → GB18030 (if it decodes cleanly with CJK) → Windows-1252.</summary>
    public static string DecodeText(byte[] data)
    {
        if (data.Length >= 3 && data[0] == 0xEF && data[1] == 0xBB && data[2] == 0xBF)
        {
            return Encoding.UTF8.GetString(data, 3, data.Length - 3);
        }

        if (data.Length >= 2 && data[0] == 0xFF && data[1] == 0xFE)
        {
            return Encoding.Unicode.GetString(data, 2, data.Length - 2);
        }

        if (data.Length >= 2 && data[0] == 0xFE && data[1] == 0xFF)
        {
            return Encoding.BigEndianUnicode.GetString(data, 2, data.Length - 2);
        }

        try
        {
            return new UTF8Encoding(false, true).GetString(data);
        }
        catch (DecoderFallbackException)
        {
        }

        try
        {
            var gb = Encoding.GetEncoding(54936, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback).GetString(data);
            if (gb.Any(Core.Text.TextNormalizer.IsCjk))
            {
                return gb;
            }
        }
        catch (DecoderFallbackException)
        {
        }

        return Encoding.GetEncoding(1252).GetString(data);
    }

    private static bool LooksBinary(string text)
    {
        var sample = text.Length > 4096 ? text[..4096] : text;
        var control = sample.Count(c => c < 0x20 && c != '\n' && c != '\r' && c != '\t');
        return sample.Length > 0 && control > sample.Length / 20;
    }

    private static string? NullIfBlank(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    [GeneratedRegex(@"<title[^>]*>(.*?)</title>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex TitleTag();

    [GeneratedRegex(@"<(script|style|noscript|svg|head)\b[^>]*>.*?</\1>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex ScriptStyle();

    [GeneratedRegex(@"</?(p|div|br|li|tr|h[1-6]|section|article|table|ul|ol)\b[^>]*>", RegexOptions.IgnoreCase)]
    private static partial Regex BlockTags();

    [GeneratedRegex(@"<[^>]+>")]
    private static partial Regex AnyTag();
}
