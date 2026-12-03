using System.Security.Cryptography;
using System.Text;
using LocalSearch.App.Api;
using LocalSearch.App.Desktop;
using LocalSearch.App.Hosting;
using LocalSearch.App.Security;
using LocalSearch.Indexing.Pipeline;
using System.Windows.Forms;
using Velopack;

namespace LocalSearch.App;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        // Installer hooks (install/update/uninstall) run and exit here when invoked by Velopack.
        VelopackApp.Build()
            .OnBeforeUninstallFastCallback(_ => UninstallCleanup())
            .Run();

        if (args.Length > 0 && args[0] == "--planner-worker")
        {
            // Interactive work: run at normal priority even though the indexer (parent) runs below normal.
            System.Diagnostics.Process.GetCurrentProcess().PriorityClass = System.Diagnostics.ProcessPriorityClass.Normal;
            return LocalSearch.App.Search.LlmQueryPlanner.RunWorker(args);
        }

        var dev = Environment.GetEnvironmentVariable("LOCALSEARCH_DEV") == "1";
        var headless = dev && Environment.GetEnvironmentVariable("LOCALSEARCH_NO_WINDOW") == "1" || args.Contains("--headless");
        var paths = new AppPaths();

        // One instance per data folder: later launches just bring the window forward.
        var id = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(paths.DataDir.ToUpperInvariant())))[..16];
        using var mutex = new Mutex(true, $@"Local\WindowsLocalSearch-{id}", out var first);
        using var showSignal = new EventWaitHandle(false, EventResetMode.AutoReset, $@"Local\WindowsLocalSearch-Show-{id}");
        if (!first)
        {
            showSignal.Set();
            return 0;
        }

        var runtime = new AppRuntime(dev, headless);
        var app = AppHostBuilder.Build(args, paths, runtime);
        app.StartAsync().GetAwaiter().GetResult();
        AppHostBuilder.Activate(app);

        if (headless)
        {
            var sessions = app.Services.GetRequiredService<SessionManager>();
            Console.WriteLine($"Local Search is running at {runtime.BaseUrl}");
            Console.WriteLine($"Sign in: {runtime.BaseUrl}/auth?t={sessions.DevToken ?? sessions.IssueBootstrapToken()}");
            app.WaitForShutdown();
        }
        else
        {
            Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            using var tray = new TrayContext(
                args.Contains("--background"),
                runtime,
                app.Services.GetRequiredService<SessionManager>(),
                app.Services.GetRequiredService<Indexer>(),
                app.Services.GetRequiredService<SettingsStore>(),
                paths,
                app.Services.GetRequiredService<MainWindowHandle>(),
                showSignal);
            Application.Run(tray);
        }

        app.Services.GetRequiredService<Indexer>().DisposeAsync().AsTask().Wait(TimeSpan.FromSeconds(10));
        app.Services.GetRequiredService<Updater>().ApplyOnExit();
        app.StopAsync().Wait(TimeSpan.FromSeconds(5));
        return 0;
    }

    /// <summary>Uninstall removes the index, thumbnails, models and logs (all rebuildable).</summary>
    private static void UninstallCleanup()
    {
        try
        {
            StartupRegistration.Apply(false);
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LocalSearch");
            if (Directory.Exists(dir))
            {
                Directory.Delete(dir, recursive: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Best effort; a locked file shouldn't block uninstall.
        }
    }
}
