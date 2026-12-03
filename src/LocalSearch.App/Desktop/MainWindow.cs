using System.Drawing;
using System.Windows.Forms;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace LocalSearch.App.Desktop;

/// <summary>
/// The app window: a WebView2 host locked to the loopback origin. External links open in the default
/// browser. Closing hides to the tray (configurable). A global hotkey brings it back.
/// </summary>
internal sealed partial class MainWindow : Form
{
    private const int WmHotkey = 0x0312;
    private const int HotkeyId = 0x4C53;
    private readonly WebView2 _web = new() { Dock = DockStyle.Fill, DefaultBackgroundColor = Color.FromArgb(247, 247, 250) };
    private readonly string _origin;
    private readonly Func<string> _authUrl;
    private readonly string _userDataDir;
    private readonly Func<bool> _closeToTray;
    private bool _allowClose;

    public MainWindow(string origin, Func<string> authUrl, string userDataDir, Func<bool> closeToTray)
    {
        _origin = origin;
        _authUrl = authUrl;
        _userDataDir = userDataDir;
        _closeToTray = closeToTray;
        Text = "Local Search";
        Icon = TrayContext.LoadIcon("app.ico");
        StartPosition = FormStartPosition.CenterScreen;
        var area = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1600, 1000);
        Size = new Size(Math.Min(1440, area.Width - 80), Math.Min(940, area.Height - 60));
        MinimumSize = new Size(720, 520);
        BackColor = Color.FromArgb(247, 247, 250);
        Controls.Add(_web);
    }

    public event Action? WebViewFailed;

    protected override async void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        ApplyTitleBarTheme(SystemUsesDarkTheme());
        RegisterHotKey(Handle, HotkeyId, ModControl | ModAlt | ModNoRepeat, (uint)Keys.Space);
        try
        {
            var env = await CoreWebView2Environment.CreateAsync(null, _userDataDir).ConfigureAwait(true);
            await _web.EnsureCoreWebView2Async(env).ConfigureAwait(true);
            var core = _web.CoreWebView2;
            core.Settings.AreDevToolsEnabled = Debugger.IsAttached;
            core.Settings.IsStatusBarEnabled = false;
            core.Settings.AreBrowserAcceleratorKeysEnabled = true;
            core.Settings.IsZoomControlEnabled = true;
            core.NavigationStarting += (_, args) =>
            {
                if (!args.Uri.StartsWith(_origin, StringComparison.OrdinalIgnoreCase))
                {
                    args.Cancel = true;
                    OpenExternal(args.Uri);
                }
            };
            core.NewWindowRequested += (_, args) =>
            {
                args.Handled = true;
                OpenExternal(args.Uri);
            };
            core.DocumentTitleChanged += (_, _) => Text = string.IsNullOrWhiteSpace(core.DocumentTitle) ? "Local Search" : core.DocumentTitle;
            // The page tells us its theme so the title bar matches (light/dark).
            core.WebMessageReceived += (_, args) =>
            {
                var msg = args.TryGetWebMessageAsString();
                if (msg is "theme:dark" or "theme:light")
                {
                    ApplyTitleBarTheme(msg == "theme:dark");
                }
            };
            _web.Source = new Uri(_authUrl());
        }
        catch (Exception ex) when (ex is WebView2RuntimeNotFoundException or COMException or InvalidOperationException)
        {
            WebViewFailed?.Invoke();
        }
    }

    private void ApplyTitleBarTheme(bool dark)
    {
        var value = dark ? 1 : 0;
        _ = DwmSetWindowAttribute(Handle, 20, ref value, sizeof(int)); // DWMWA_USE_IMMERSIVE_DARK_MODE
        var bg = dark ? Color.FromArgb(14, 16, 20) : Color.FromArgb(245, 246, 250);
        BackColor = bg;
        _web.DefaultBackgroundColor = bg;
    }

    private static bool SystemUsesDarkTheme()
    {
        using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
        return key?.GetValue("AppsUseLightTheme") is int v && v == 0;
    }

    [LibraryImport("dwmapi.dll")]
    private static partial int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    private static void OpenExternal(string uri)
    {
        if (Uri.TryCreate(uri, UriKind.Absolute, out var u) && (u.Scheme == Uri.UriSchemeHttps || u.Scheme == Uri.UriSchemeHttp))
        {
            using var p = Process.Start(new ProcessStartInfo(u.AbsoluteUri) { UseShellExecute = true });
        }
    }

    public void ShowAndFocus()
    {
        if (!Visible)
        {
            Show();
        }

        if (WindowState == FormWindowState.Minimized)
        {
            WindowState = FormWindowState.Normal;
        }

        Activate();
        BringToFront();
        _web.Focus();
        _ = _web.CoreWebView2?.ExecuteScriptAsync("window.dispatchEvent(new CustomEvent('ls-focus-search'))");
    }

    public void ReallyClose()
    {
        _allowClose = true;
        Close();
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (!_allowClose && e.CloseReason == CloseReason.UserClosing && _closeToTray())
        {
            e.Cancel = true;
            Hide();
            return;
        }

        UnregisterHotKey(Handle, HotkeyId);
        base.OnFormClosing(e);
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WmHotkey && m.WParam == HotkeyId)
        {
            if (Visible && ContainsFocus)
            {
                Hide();
            }
            else
            {
                ShowAndFocus();
            }

            return;
        }

        base.WndProc(ref m);
    }

    private const uint ModAlt = 0x0001;
    private const uint ModControl = 0x0002;
    private const uint ModNoRepeat = 0x4000;

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool UnregisterHotKey(IntPtr hWnd, int id);
}
