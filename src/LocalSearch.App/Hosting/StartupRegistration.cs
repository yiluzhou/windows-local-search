using Microsoft.Win32;

namespace LocalSearch.App.Hosting;

/// <summary>"Start with Windows" via the per-user Run key (no admin). Starts minimized to the tray.</summary>
public static class StartupRegistration
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "LocalSearch";

    public static void Apply(bool enabled)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
            if (key is null)
            {
                return;
            }

            if (enabled && LauncherPath() is { } exe)
            {
                key.SetValue(ValueName, $"\"{exe}\" --background");
            }
            else if (!enabled && key.GetValue(ValueName) is not null)
            {
                key.DeleteValue(ValueName, throwOnMissingValue: false);
            }
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            // Not critical.
        }
    }

    /// <summary>The stable launcher path (Velopack keeps a stub exe above the versioned "current" folder).</summary>
    private static string? LauncherPath()
    {
        var exe = Environment.ProcessPath;
        if (exe is null)
        {
            return null;
        }

        var dir = Path.GetDirectoryName(exe);
        if (dir is not null && Path.GetFileName(dir).Equals("current", StringComparison.OrdinalIgnoreCase))
        {
            var stub = Path.Combine(Path.GetDirectoryName(dir)!, Path.GetFileName(exe));
            if (File.Exists(stub))
            {
                return stub;
            }
        }

        return exe;
    }
}
