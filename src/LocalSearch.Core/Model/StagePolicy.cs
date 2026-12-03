namespace LocalSearch.Core.Model;

/// <summary>Initial per-stage status (0 pending / 2 n/a / 4 skipped) for a freshly discovered or changed file.</summary>
public readonly record struct StageStatus(int Thumb, int Embed, int Ocr, int Text, int TextVec, int Caption);

public static class StagePolicy
{
    public const long MaxImageBytes = 256L * 1024 * 1024;
    public const long MaxTextFileBytes = 64L * 1024 * 1024;
    public const long MaxDocumentBytes = 512L * 1024 * 1024;

    private const int P = 0;
    private const int NA = 2;
    private const int Skip = 4;

    public static StageStatus Initial(ItemKind kind, string ext, long size, bool isDir)
    {
        if (isDir)
        {
            return new StageStatus(NA, NA, NA, NA, NA, NA);
        }

        var handler = FileKinds.HandlerOf(ext);
        switch (kind)
        {
            case ItemKind.Image when handler == ContentHandler.Image:
                return size > MaxImageBytes || size == 0
                    ? new StageStatus(Skip, Skip, NA, NA, NA, NA)
                    : new StageStatus(P, P, NA, NA, NA, P);
            case ItemKind.Image:
            case ItemKind.Video:
                return new StageStatus(P, NA, NA, NA, NA, NA);
        }

        switch (handler)
        {
            case ContentHandler.Pdf:
            case ContentHandler.Docx:
            case ContentHandler.Pptx:
                return size > MaxDocumentBytes ? new StageStatus(P, NA, NA, Skip, NA, NA) : new StageStatus(P, NA, NA, P, P, NA);
            case ContentHandler.Xlsx:
                return size > MaxDocumentBytes ? new StageStatus(NA, NA, NA, Skip, NA, NA) : new StageStatus(NA, NA, NA, P, P, NA);
            case ContentHandler.PlainText:
            case ContentHandler.Html:
                if (size > MaxTextFileBytes)
                {
                    return new StageStatus(NA, NA, NA, Skip, NA, NA);
                }

                // Code and logs are searchable by text, but semantic vectors are for prose.
                var semantic = kind is ItemKind.Document or ItemKind.Spreadsheet && ext is not ("log" or "csv" or "tsv");
                return new StageStatus(NA, NA, NA, P, semantic ? P : NA, NA);
            default:
                return new StageStatus(NA, NA, NA, NA, NA, NA);
        }
    }
}
