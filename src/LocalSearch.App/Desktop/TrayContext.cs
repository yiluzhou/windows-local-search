using System.Drawing;
using System.Windows.Forms;
using System.Diagnostics;
using LocalSearch.App.Security;
using LocalSearch.Indexing.Pipeline;

namespace LocalSearch.App.Desktop;

/// <summary>Tray icon + main window lifetime. Exiting the tray menu shuts the app down.</summary>
internal sealed class TrayContext : ApplicationContext
{
    private readonly NotifyIcon _tray;
    private readonly MainWindow _window;
    private readonly AppRuntime _runtime;
    private readonly SessionManager _sessions;
    private readonly Indexer _indexer;
    private readonly ToolStripMenuItem _pauseItem;
    private bool _shownHint;

    public TrayContext(bool startHidden, AppRuntime runtime, SessionManager sessions, Indexer indexer, SettingsStore settings, AppPaths paths, Api.MainWindowHandle handle, EventWaitHandle showSignal)
    {
        _runtime = runtime;
        _sessions = sessions;
        _indexer = indexer;
        _window = new MainWindow(runtime.BaseUrl, () => AuthUrl("/"), paths.WebViewDir, () => settings.Current.CloseToTray);
        _window.WebViewFailed += () =>
        {
            // No WebView2 runtime: fall back to an app-style browser window.
            _window.Hide();
            OpenInBrowser();
        };
        _window.FormClosed += (_, _) => ExitThread();
        _window.VisibleChanged += (_, _) =>
        {
            if (!_window.Visible && !_shownHint)
            {
                _shownHint = true;
                _tray?.ShowBalloonTip(4000, "Local Search is still running", "It keeps your index up to date. Press Ctrl+Alt+Space to search anytime.", ToolTipIcon.Info);
            }
        };
        handle.Handle = _window.Handle;

        _pauseItem = new ToolStripMenuItem("Pause indexing", null, (_, _) => TogglePause());
        var menu = new ContextMenuStrip();
        menu.Items.Add(new ToolStripMenuItem("Open Local Search", null, (_, _) => _window.ShowAndFocus()) { Font = new Font(menu.Font, FontStyle.Bold) });
        menu.Items.Add(new ToolStripMenuItem("Open in browser", null, (_, _) => OpenInBrowser()));
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(_pauseItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(new ToolStripMenuItem("Quit", null, (_, _) => Quit()));

        _tray = new NotifyIcon
        {
            Icon = LoadIcon("tray.ico"),
            Text = "Local Search",
            Visible = true,
            ContextMenuStrip = menu,
        };
        _tray.MouseClick += (_, e) =>
        {
            if (e.Button == MouseButtons.Left)
            {
                _window.ShowAndFocus();
            }
        };

        // Second launches signal us to show the window.
        ThreadPool.RegisterWaitForSingleObject(showSignal, (_, _) => _window.BeginInvoke(_window.ShowAndFocus), null, -1, executeOnlyOnce: false);
        if (!startHidden)
        {
            _window.Show();
        }
        else
        {
            _shownHint = true;
            _ = _window.Handle; // create the handle so the hotkey works while hidden
        }
    }

    private string AuthUrl(string next) => $"{_runtime.BaseUrl}/auth?t={_sessions.IssueBootstrapToken()}&next={Uri.EscapeDataString(next)}";

    private void OpenInBrowser()
    {
        using var p = Process.Start(new ProcessStartInfo(AuthUrl("/")) { UseShellExecute = true });
    }

    private void TogglePause()
    {
        if (_indexer.Activity.Paused)
        {
            _indexer.Resume();
            _pauseItem.Text = "Pause indexing";
        }
        else
        {
            _indexer.Pause();
            _pauseItem.Text = "Resume indexing";
        }
    }

    private void Quit()
    {
        _tray.Visible = false;
        _window.ReallyClose();
    }

    public static Icon LoadIcon(string name)
    {
        using var s = typeof(TrayContext).Assembly.GetManifestResourceStream(name);
        return s is null ? SystemIcons.Application : new Icon(s);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _tray.Dispose();
            _window.Dispose();
        }

        base.Dispose(disposing);
    }
}
