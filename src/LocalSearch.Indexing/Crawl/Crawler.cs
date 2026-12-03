using LocalSearch.Core.Model;

namespace LocalSearch.Indexing.Crawl;

/// <summary>Folder/file exclusion rules: well-known junk folders plus user patterns.</summary>
public sealed class ExcludeRules
{
    public static readonly IReadOnlyList<string> DefaultFolderNames =
    [
        "$recycle.bin", "system volume information", "recovery", "config.msi", ".git", ".svn", ".hg", "node_modules",
        "__pycache__", ".vs", ".idea", ".gradle", ".cache", ".nuget", ".pnpm-store", ".venv", "venv",
        "windows", "program files", "program files (x86)", "programdata", "appdata", "msocache", "$windows.~bt", "$windows.~ws",
        "obj", "site-packages", ".tox", ".mypy_cache", ".pytest_cache", "$tmp", "temp",
    ];

    private readonly HashSet<string> _names;
    private readonly List<string> _pathPrefixes = [];
    private readonly List<string> _nameSuffixes = [];

    public ExcludeRules(IEnumerable<string>? userPatterns = null, bool includeDefaults = true)
    {
        _names = includeDefaults ? new HashSet<string>(DefaultFolderNames, StringComparer.OrdinalIgnoreCase) : new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in userPatterns ?? [])
        {
            var p = raw.Trim();
            if (p.Length == 0)
            {
                continue;
            }

            if (p.Contains('\\', StringComparison.Ordinal) || p.Contains(':', StringComparison.Ordinal))
            {
                _pathPrefixes.Add(p.TrimEnd('\\') + "\\");
            }
            else if (p.StartsWith("*.", StringComparison.Ordinal))
            {
                _nameSuffixes.Add(p[1..]);
            }
            else
            {
                _names.Add(p);
            }
        }
    }

    public bool ExcludesFolder(string name, string fullPath) =>
        _names.Contains(name)
        || _pathPrefixes.Exists(prefix => (fullPath + "\\").StartsWith(prefix, StringComparison.OrdinalIgnoreCase));

    public bool ExcludesFile(string name) =>
        _nameSuffixes.Exists(s => name.EndsWith(s, StringComparison.OrdinalIgnoreCase))
        || name.StartsWith("~$", StringComparison.Ordinal) // Office lock files
        || name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)
        || name.Equals("thumbs.db", StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// Breadth-limited, iterative directory walk. Skips reparse points (no junction loops), hidden/system
/// entries and excluded folders. Yields batches so the catalog can upsert in large transactions.
/// </summary>
public static class Crawler
{
    private static readonly EnumerationOptions Options = new()
    {
        IgnoreInaccessible = true,
        RecurseSubdirectories = false,
        AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.System | FileAttributes.Hidden | FileAttributes.Offline,
        ReturnSpecialDirectories = false,
        BufferSize = 64 * 1024,
    };

    public static IEnumerable<List<DiscoveredEntry>> Walk(string root, ExcludeRules rules, int batchSize, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(rules);
        var stack = new Stack<string>();
        stack.Push(Path.GetFullPath(root).TrimEnd('\\') is { Length: 2 } drive ? drive + "\\" : Path.GetFullPath(root).TrimEnd('\\'));
        var batch = new List<DiscoveredEntry>(batchSize);
        while (stack.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            var dir = stack.Pop();
            IEnumerable<FileSystemInfo> entries;
            try
            {
                entries = new DirectoryInfo(dir).EnumerateFileSystemInfos("*", Options);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                continue;
            }

            var subdirs = new List<string>();
            using (var e = entries.GetEnumerator())
            {
                while (true)
                {
                    FileSystemInfo info;
                    try
                    {
                        if (!e.MoveNext())
                        {
                            break;
                        }

                        info = e.Current;
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        break;
                    }

                    var entry = ToEntry(info, dir, rules);
                    if (entry is null)
                    {
                        continue;
                    }

                    batch.Add(entry);
                    if (entry.IsDir)
                    {
                        subdirs.Add(entry.Path);
                    }

                    if (batch.Count >= batchSize)
                    {
                        yield return batch;
                        batch = new List<DiscoveredEntry>(batchSize);
                    }
                }
            }

            // Push in reverse so we visit folders in name order (stable, HDD-friendly).
            subdirs.Sort(StringComparer.OrdinalIgnoreCase);
            for (var i = subdirs.Count - 1; i >= 0; i--)
            {
                stack.Push(subdirs[i]);
            }
        }

        if (batch.Count > 0)
        {
            yield return batch;
        }
    }

    public static DiscoveredEntry? ToEntry(FileSystemInfo info, string dir, ExcludeRules rules)
    {
        ArgumentNullException.ThrowIfNull(info);
        ArgumentNullException.ThrowIfNull(rules);
        try
        {
            var isDir = (info.Attributes & FileAttributes.Directory) != 0;
            if (isDir ? rules.ExcludesFolder(info.Name, info.FullName) : rules.ExcludesFile(info.Name))
            {
                return null;
            }

            var ext = isDir ? string.Empty : FileKinds.Normalize(Path.GetExtension(info.Name));
            var size = isDir ? 0 : ((FileInfo)info).Length;
            return new DiscoveredEntry(info.FullName, dir, info.Name, ext, isDir, size,
                new DateTimeOffset(info.LastWriteTimeUtc).ToUnixTimeMilliseconds(),
                new DateTimeOffset(info.CreationTimeUtc).ToUnixTimeMilliseconds());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public static DiscoveredEntry? Stat(string path, ExcludeRules rules)
    {
        try
        {
            FileSystemInfo info = Directory.Exists(path) ? new DirectoryInfo(path) : new FileInfo(path);
            if (!info.Exists || (info.Attributes & (FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReparsePoint)) != 0)
            {
                return null;
            }

            return ToEntry(info, Path.GetDirectoryName(info.FullName) ?? string.Empty, rules);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }
}
