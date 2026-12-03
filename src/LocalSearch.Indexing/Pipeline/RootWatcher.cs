using System.Collections.Concurrent;
using LocalSearch.Core.Model;
using Microsoft.Extensions.Logging;

namespace LocalSearch.Indexing.Pipeline;

/// <summary>
/// Watches one root with FileSystemWatcher, coalesces bursts of events for 2 seconds and hands the
/// affected paths to the indexer. On buffer overflow it falls back to a full rescan of the root.
/// </summary>
internal sealed partial class RootWatcher : IDisposable
{
    private readonly RootInfo _root;
    private readonly Indexer _indexer;
    private readonly ILogger _log;
    private readonly FileSystemWatcher _watcher;
    private readonly ConcurrentDictionary<string, byte> _pending = new(StringComparer.OrdinalIgnoreCase);
    private readonly Timer _timer;
    private readonly CancellationTokenSource _cts = new();
    private int _flushing;

    public RootWatcher(RootInfo root, Indexer indexer, ILogger log)
    {
        _root = root;
        _indexer = indexer;
        _log = log;
        _timer = new Timer(_ => _ = FlushAsync(), null, Timeout.Infinite, Timeout.Infinite);
        _watcher = new FileSystemWatcher(root.Path)
        {
            IncludeSubdirectories = true,
            InternalBufferSize = 64 * 1024,
            NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size,
        };
        _watcher.Created += (_, e) => Add(e.FullPath);
        _watcher.Changed += (_, e) => Add(e.FullPath);
        _watcher.Deleted += (_, e) => Add(e.FullPath);
        _watcher.Renamed += (_, e) =>
        {
            Add(e.OldFullPath);
            Add(e.FullPath);
        };
        _watcher.Error += (_, e) =>
        {
            LogOverflow(_log, _root.Id, e.GetException().Message);
            _indexer.RequestScan(_root.Id);
        };
        _watcher.EnableRaisingEvents = true;
    }

    private void Add(string path)
    {
        _pending[path] = 0;
        _timer.Change(TimeSpan.FromSeconds(2), Timeout.InfiniteTimeSpan);
    }

    private async Task FlushAsync()
    {
        if (Interlocked.Exchange(ref _flushing, 1) == 1)
        {
            _timer.Change(TimeSpan.FromSeconds(1), Timeout.InfiniteTimeSpan);
            return;
        }

        try
        {
            var paths = _pending.Keys.ToList();
            foreach (var p in paths)
            {
                _pending.TryRemove(p, out _);
            }

            if (paths.Count > 0)
            {
                await _indexer.ApplyChangesAsync(_root, paths, _cts.Token).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or Microsoft.Data.Sqlite.SqliteException)
        {
            LogFlushFailed(_log, _root.Id, ex.Message);
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            Interlocked.Exchange(ref _flushing, 0);
        }
    }

    public void Dispose()
    {
        _cts.Cancel();
        _watcher.Dispose();
        _timer.Dispose();
        _cts.Dispose();
    }

    [LoggerMessage(1101, LogLevel.Warning, "Watcher for root {RootId} overflowed ({Message}); rescanning")]
    private static partial void LogOverflow(ILogger log, long rootId, string message);

    [LoggerMessage(1102, LogLevel.Warning, "Applying changes for root {RootId} failed: {Message}")]
    private static partial void LogFlushFailed(ILogger log, long rootId, string message);
}
