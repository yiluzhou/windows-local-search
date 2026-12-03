using System.Net;

namespace LocalSearch.App;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            Args = args,
            ContentRootPath = AppContext.BaseDirectory,
            WebRootPath = Path.Combine(AppContext.BaseDirectory, "wwwroot"),
        });

        var port = int.TryParse(Environment.GetEnvironmentVariable("LOCALSEARCH_PORT"), out var p) ? p : 47800;
        builder.WebHost.ConfigureKestrel(k => k.Listen(IPAddress.Loopback, port));

        var app = builder.Build();
        app.UseDefaultFiles();
        app.UseStaticFiles();
        app.MapGet("/api/health", () => Results.Ok(new { status = "ok", version = typeof(Program).Assembly.GetName().Version?.ToString() }));
        app.MapFallbackToFile("index.html");
        app.Run();
        return 0;
    }
}
