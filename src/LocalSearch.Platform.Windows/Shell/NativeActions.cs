using System.Diagnostics;
using System.Windows.Forms;

namespace LocalSearch.Platform.Windows.Shell;

/// <summary>
/// The only things the UI can ask the OS to do with a file. Callers pass catalog paths (resolved
/// from opaque item ids on the server), never browser-supplied paths.
/// </summary>
public static class NativeActions
{
    /// <summary>Opens a file with its default app (no verbs, no arguments).</summary>
    public static bool Open(string path)
    {
        if (!File.Exists(path) && !Directory.Exists(path))
        {
            return false;
        }

        using var p = Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        return true;
    }

    /// <summary>Opens Explorer with the file selected.</summary>
    public static bool Reveal(string path)
    {
        if (File.Exists(path) || Directory.Exists(path))
        {
            using var p = Process.Start(new ProcessStartInfo("explorer.exe") { ArgumentList = { "/select,", path }, UseShellExecute = false });
            return true;
        }

        var dir = Path.GetDirectoryName(path);
        if (dir is not null && Directory.Exists(dir))
        {
            using var p = Process.Start(new ProcessStartInfo("explorer.exe") { ArgumentList = { dir }, UseShellExecute = false });
            return true;
        }

        return false;
    }

    /// <summary>Shows the modern folder picker on a dedicated STA thread; returns null if cancelled.</summary>
    public static Task<string?> PickFolderAsync(string? title, IntPtr owner = default)
    {
        var tcs = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var t = new Thread(() =>
        {
            try
            {
                using var dialog = new FolderBrowserDialog
                {
                    Description = title ?? "Choose a folder to search",
                    UseDescriptionForTitle = true,
                    ShowNewFolderButton = false,
                };
                var result = owner != IntPtr.Zero ? dialog.ShowDialog(new Win32Window(owner)) : dialog.ShowDialog(new TopMostOwner());
                tcs.TrySetResult(result == DialogResult.OK ? dialog.SelectedPath : null);
            }
            catch (Exception ex)
            {
                tcs.TrySetException(ex);
            }
        })
        {
            IsBackground = true,
        };
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        return tcs.Task;
    }

    private sealed class Win32Window(IntPtr handle) : IWin32Window
    {
        public IntPtr Handle { get; } = handle;
    }

    /// <summary>An invisible top-most owner so the dialog appears in front of the browser.</summary>
    private sealed class TopMostOwner : IWin32Window
    {
        private readonly Form _form = new() { TopMost = true, ShowInTaskbar = false, Opacity = 0, StartPosition = FormStartPosition.CenterScreen, Size = new System.Drawing.Size(1, 1) };

        public TopMostOwner()
        {
            _form.Show();
            _form.Activate();
        }

        public IntPtr Handle => _form.Handle;
    }
}
