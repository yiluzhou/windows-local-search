using Velopack;
using Velopack.Sources;

namespace LocalSearch.App.Hosting;

/// <summary>
/// Background auto-update from GitHub Releases (installed builds only). Updates download quietly and
/// are applied the next time the app restarts, or immediately when the user chooses "Restart to update".
/// </summary>
public sealed partial class Updater
{
    public const string RepoUrl = "https://github.com/yiluzhou/windows-local-search";
    private readonly ILogger<Updater> _log;
    private UpdateManager? _manager;
    private UpdateInfo? _pending;

    public Updater(ILogger<Updater> log)
    {
        _log = log;
    }

    public event Action? Changed;

    public string? ReadyVersion { get; private set; }

    public bool IsInstalled => _manager?.IsInstalled == true;

    public void Start(CancellationToken ct)
    {
        try
        {
            _manager = new UpdateManager(new GithubSource(RepoUrl, null, prerelease: false));
        }
        catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException)
        {
            return;
        }

        if (!_manager.IsInstalled)
        {
            return; // dev / portable runs don't self-update
        }

        _ = Task.Run(async () =>
        {
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    var info = await _manager.CheckForUpdatesAsync().ConfigureAwait(false);
                    if (info is not null)
                    {
                        await _manager.DownloadUpdatesAsync(info, cancelToken: ct).ConfigureAwait(false);
                        _pending = info;
                        ReadyVersion = info.TargetFullRelease.Version.ToString();
                        Changed?.Invoke();
                        LogReady(_log, ReadyVersion);
                        return;
                    }
                }
                catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidOperationException or TaskCanceledException)
                {
                    LogCheckFailed(_log, ex.Message);
                }

                await Task.Delay(TimeSpan.FromHours(6), ct).ConfigureAwait(false);
            }
        }, ct);
    }

    /// <summary>Applies the downloaded update on exit (also happens automatically on next start).</summary>
    public void ApplyOnExit()
    {
        if (_manager is not null && _pending is not null)
        {
            _manager.WaitExitThenApplyUpdates(_pending.TargetFullRelease, silent: true, restart: false);
        }
    }

    public void ApplyAndRestart()
    {
        if (_manager is not null && _pending is not null)
        {
            _manager.ApplyUpdatesAndRestart(_pending.TargetFullRelease);
        }
    }

    [LoggerMessage(1201, LogLevel.Information, "Update {Version} downloaded; it will be installed on restart")]
    private static partial void LogReady(ILogger log, string version);

    [LoggerMessage(1202, LogLevel.Information, "Update check failed: {Message}")]
    private static partial void LogCheckFailed(ILogger log, string message);
}
