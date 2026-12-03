using System.Collections.Frozen;

namespace LocalSearch.Core.Model;

public enum ItemKind
{
    Other = 0,
    Folder = 1,
    Image = 2,
    Video = 3,
    Audio = 4,
    Document = 5,      // pdf, doc(x), rtf, odt, txt, md
    Spreadsheet = 6,
    Presentation = 7,
    Code = 8,
    Archive = 9,
    Executable = 10,   // binaries, system files: indexed by name only
    Email = 11,
}

/// <summary>How the indexer should treat a file's content.</summary>
public enum ContentHandler
{
    None = 0,
    PlainText,
    Html,
    Pdf,
    Docx,
    Xlsx,
    Pptx,
    Image,
}

public static class FileKinds
{
    private static readonly FrozenDictionary<string, (ItemKind Kind, ContentHandler Handler)> Map = Build();

    public static ItemKind KindOf(string extension) =>
        Map.TryGetValue(Normalize(extension), out var v) ? v.Kind : ItemKind.Other;

    public static ContentHandler HandlerOf(string extension) =>
        Map.TryGetValue(Normalize(extension), out var v) ? v.Handler : ContentHandler.None;

    public static IReadOnlyList<string> ExtensionsWithHandler(ContentHandler handler) =>
        Map.Where(p => p.Value.Handler == handler).Select(p => p.Key).Order(StringComparer.Ordinal).ToArray();

    public static string Normalize(string extension) =>
        extension.TrimStart('.').ToLowerInvariant();

    /// <summary>Extensions grouped by kind, for UI filters and query interpretation.</summary>
    public static IReadOnlyList<string> ExtensionsOf(ItemKind kind) =>
        Map.Where(p => p.Value.Kind == kind).Select(p => p.Key).Order(StringComparer.Ordinal).ToArray();

    private static FrozenDictionary<string, (ItemKind, ContentHandler)> Build()
    {
        var d = new Dictionary<string, (ItemKind, ContentHandler)>(StringComparer.Ordinal);
        void Add(ItemKind k, ContentHandler h, params string[] exts)
        {
            foreach (var e in exts)
            {
                d[e] = (k, h);
            }
        }

        Add(ItemKind.Image, ContentHandler.Image, "jpg", "jpeg", "jpe", "jfif", "png", "gif", "bmp", "tif", "tiff", "webp", "heic", "heif", "ico", "jxr", "wdp", "dng", "cr2", "cr3", "nef", "arw", "orf", "rw2", "raf", "avif");
        Add(ItemKind.Image, ContentHandler.None, "psd", "svg", "ai", "eps", "raw");
        Add(ItemKind.Video, ContentHandler.None, "mp4", "mov", "m4v", "avi", "wmv", "mkv", "flv", "webm", "mpg", "mpeg", "3gp", "mts", "m2ts");
        Add(ItemKind.Audio, ContentHandler.None, "mp3", "wav", "flac", "aac", "m4a", "ogg", "wma", "opus", "aiff");
        Add(ItemKind.Document, ContentHandler.Pdf, "pdf");
        Add(ItemKind.Document, ContentHandler.Docx, "docx", "dotx");
        Add(ItemKind.Document, ContentHandler.None, "doc", "odt", "pages", "wps", "docm", "dotm");
        Add(ItemKind.Document, ContentHandler.PlainText, "txt", "md", "markdown", "rtf", "tex", "rst", "org", "log", "nfo");
        Add(ItemKind.Document, ContentHandler.Html, "htm", "html", "xhtml", "mht", "mhtml");
        Add(ItemKind.Spreadsheet, ContentHandler.Xlsx, "xlsx", "xltx");
        Add(ItemKind.Spreadsheet, ContentHandler.PlainText, "csv", "tsv");
        Add(ItemKind.Spreadsheet, ContentHandler.None, "xls", "xlsm", "xlsb", "ods", "numbers");
        Add(ItemKind.Presentation, ContentHandler.Pptx, "pptx", "potx", "ppsx");
        Add(ItemKind.Presentation, ContentHandler.None, "ppt", "pptm", "pps", "odp", "key");
        Add(ItemKind.Code, ContentHandler.PlainText, "cs", "js", "jsx", "ts", "tsx", "py", "java", "c", "h", "cpp", "hpp", "cc", "go", "rs", "rb", "php", "swift", "kt", "m", "r", "sql", "sh", "ps1", "bat", "cmd", "json", "xml", "yaml", "yml", "toml", "ini", "cfg", "conf", "css", "scss", "less", "vue", "lua", "pl", "scala", "dart", "jl", "ipynb", "csproj", "sln", "props", "gradle", "cmake", "mk", "f90", "vb");
        Add(ItemKind.Archive, ContentHandler.None, "zip", "rar", "7z", "tar", "gz", "bz2", "xz", "tgz", "cab", "iso", "dmg");
        Add(ItemKind.Executable, ContentHandler.None, "exe", "dll", "sys", "msi", "msp", "com", "scr", "ocx", "drv", "cpl", "efi", "lib", "obj", "pdb", "so", "dylib", "bin", "dat", "tmp", "cat", "inf", "mui", "manifest", "pyc", "class", "jar", "apk", "vhd", "vhdx", "vmdk", "vdi", "lnk", "db", "otf", "ttf", "ttc", "fon", "woff", "woff2", "mod", "sth", "dcp", "etl", "evtx", "reg");
        Add(ItemKind.Email, ContentHandler.None, "eml", "msg", "pst", "ost", "mbox");
        return d.ToFrozenDictionary(StringComparer.Ordinal);
    }
}
