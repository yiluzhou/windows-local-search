using System.Net;
using System.Text.Json.Serialization;
using LocalSearch.AI;
using LocalSearch.AI.Models;
using LocalSearch.App.Api;
using LocalSearch.App.Search;
using LocalSearch.App.Security;
using LocalSearch.App.Status;
using LocalSearch.Core;
using LocalSearch.Core.Imaging;
using LocalSearch.Indexing.Pipeline;
using LocalSearch.Platform.Windows.Imaging;
using LocalSearch.Platform.Windows.Ocr;
using LocalSearch.Platform.Windows.Pdf;
using LocalSearch.Platform.Windows.Shell;
using LocalSearch.Storage;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;

namespace LocalSearch.App.Hosting;

/// <summary>Composition root: builds the loopback web host and all services.</summary>
public static class AppHostBuilder
{
    public const int PreferredPort = 47800;

    public static WebApplication Build(string[] args, AppPaths paths, AppRuntime runtime)
    {
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions
        {
            Args = args,
            ContentRootPath = AppContext.BaseDirectory,
            WebRootPath = Path.Combine(AppContext.BaseDirectory, "wwwroot"),
            EnvironmentName = runtime.IsDev ? "Development" : "Production",
        });

        builder.Logging.ClearProviders();
        builder.Logging.AddProvider(new FileLoggerProvider(paths.LogsDir));
        if (runtime.IsDev || runtime.NoWindow)
        {
            builder.Logging.AddSimpleConsole(o => o.SingleLine = true);
        }

        builder.Logging.AddFilter("Microsoft.AspNetCore", LogLevel.Warning);

        var port = int.TryParse(Environment.GetEnvironmentVariable("LOCALSEARCH_PORT"), out var p) ? p : PreferredPort;
        if (!IsPortFree(port))
        {
            port = 0;
        }

        builder.WebHost.ConfigureKestrel(k =>
        {
            k.Listen(IPAddress.Loopback, port);
            k.AddServerHeader = false;
            k.Limits.MaxRequestBodySize = 256 * 1024;
            k.Limits.MaxRequestLineSize = 8 * 1024;
            k.Limits.MaxRequestHeadersTotalSize = 32 * 1024;
        });
        builder.Services.ConfigureHttpJsonOptions(o =>
        {
            o.SerializerOptions.DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull;
            o.SerializerOptions.Converters.Add(new JsonStringEnumConverter());
        });

        var s = builder.Services;
        s.AddSingleton(paths);
        s.AddSingleton(runtime);
        s.AddSingleton(new SessionManager(Environment.GetEnvironmentVariable("LOCALSEARCH_DEV_TOKEN")));
        s.AddSingleton(new MainWindowHandle());
        s.AddSingleton<Updater>();
        s.AddSingleton(_ => new Catalog(paths.DataDir));
        s.AddSingleton(_ => new ThumbStore(paths.DataDir));
        s.AddSingleton<SemanticIndexes>();
        s.AddSingleton<SettingsStore>();
        s.AddSingleton(_ => new ModelManager(paths.ModelsDir));
        s.AddSingleton<IImageDecoder, WinRtImageDecoder>();
        s.AddSingleton<WinRtOcrEngine>();
        s.AddSingleton<WinRtPdfRenderer>();
        s.AddSingleton<ShellThumbnailProvider>();
        s.AddSingleton(sp => new SiglipEmbedder(sp.GetRequiredService<ModelManager>(), () => sp.GetRequiredService<Indexer>().OnnxThreads));
        s.AddSingleton<IImageEmbedder>(sp => sp.GetRequiredService<SiglipEmbedder>());
        s.AddSingleton(sp => new E5Embedder(sp.GetRequiredService<ModelManager>(), () => Math.Max(1, sp.GetRequiredService<Indexer>().OnnxThreads / 2)));
        s.AddSingleton<ITextEmbedder>(sp => sp.GetRequiredService<E5Embedder>());
        s.AddSingleton<LlmQueryPlanner>();
        s.AddSingleton<IQueryPlanner>(sp => sp.GetRequiredService<LlmQueryPlanner>());
        s.AddSingleton<IImageCaptioner>(sp => new LocalSearch.AI.Captions.FlorenceCaptioner(sp.GetRequiredService<ModelManager>(), () => Math.Max(2, sp.GetRequiredService<Indexer>().OnnxThreads)));
        s.AddSingleton(sp =>
        {
            var deps = new IndexerDependencies(
                sp.GetRequiredService<Catalog>(),
                sp.GetRequiredService<ThumbStore>(),
                sp.GetRequiredService<SemanticIndexes>(),
                sp.GetRequiredService<IImageDecoder>(),
                sp.GetRequiredService<ShellThumbnailProvider>(),
                sp.GetRequiredService<WinRtPdfRenderer>(),
                sp.GetRequiredService<WinRtOcrEngine>(),
                () => sp.GetRequiredService<IImageEmbedder>(),
                () => sp.GetRequiredService<ITextEmbedder>(),
                () => sp.GetService<IImageCaptioner>());
            var indexer = new Indexer(deps, sp.GetRequiredService<ILogger<Indexer>>())
            {
                JpegEncoder = (px, ct) => WinRtImageDecoder.EncodeJpegAsync(px, 0.82, ct),
            };
            return indexer;
        });
        s.AddSingleton(sp => new SearchService(
            sp.GetRequiredService<Catalog>(),
            sp.GetRequiredService<SemanticIndexes>(),
            sp.GetRequiredService<IImageEmbedder>(),
            sp.GetRequiredService<ITextEmbedder>(),
            sp.GetRequiredService<IImageDecoder>(),
            sp.GetService<IQueryPlanner>()));
        s.AddSingleton(sp => new StatusService(
            sp.GetRequiredService<Catalog>(),
            sp.GetRequiredService<Indexer>(),
            sp.GetRequiredService<ModelManager>(),
            sp.GetRequiredService<IImageEmbedder>(),
            sp.GetRequiredService<ITextEmbedder>(),
            sp.GetRequiredService<WinRtOcrEngine>(),
            sp.GetRequiredService<SettingsStore>(),
            sp.GetRequiredService<AppRuntime>(),
            () => sp.GetService<IImageCaptioner>()?.IsReady == true,
            () => sp.GetService<IQueryPlanner>()?.IsReady == true,
            () => sp.GetRequiredService<Updater>().ReadyVersion));

        var app = builder.Build();
        app.UseMiddleware<SecurityMiddleware>();
        app.UseDefaultFiles();
        app.UseStaticFiles(new StaticFileOptions
        {
            OnPrepareResponse = ctx =>
            {
                // Hashed assets can be cached; index.html must always be fresh.
                ctx.Context.Response.Headers.CacheControl = ctx.File.Name == "index.html" ? "no-cache" : "public, max-age=31536000, immutable";
            },
        });
        Endpoints.Map(app);
        app.MapFallback("/api/{**rest}", () => Results.NotFound(new { error = "unknown_endpoint" }));
        app.MapFallbackToFile("index.html");
        return app;
    }

    /// <summary>Wires settings → indexer and model installs → index reloads. Call after the host started.</summary>
    public static void Activate(WebApplication app)
    {
        var sp = app.Services;
        var runtime = sp.GetRequiredService<AppRuntime>();
        var addresses = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses;
        runtime.Port = new Uri(addresses.First()).Port;

        var settings = sp.GetRequiredService<SettingsStore>();
        var indexer = sp.GetRequiredService<Indexer>();
        var search = sp.GetRequiredService<SearchService>();
        var semantic = sp.GetRequiredService<SemanticIndexes>();
        var siglip = sp.GetRequiredService<SiglipEmbedder>();
        var e5 = sp.GetRequiredService<E5Embedder>();

        void Apply(AppSettings cfg)
        {
            if (cfg.PlannerEnabled)
            {
                sp.GetRequiredService<LlmQueryPlanner>().WarmUp();
            }

            var budgetChanged = indexer.Budget != cfg.CpuBudget;
            indexer.Budget = cfg.CpuBudget;
            indexer.OcrEnabled = cfg.OcrEnabled;
            indexer.CaptionsEnabled = cfg.CaptionsEnabled;
            if (budgetChanged)
            {
                siglip.Reset();
            }

            indexer.Poke();
        }

        Apply(settings.Current);
        settings.Changed += Apply;
        sp.GetRequiredService<ModelManager>().Changed += id =>
        {
            search.InvalidateCache();
            indexer.Poke();
            _ = Task.Run(search.WarmUp);
            sp.GetRequiredService<LlmQueryPlanner>().WarmUp();
        };

        // Pre-load vector indexes so the first AI query is fast.
        _ = Task.Run(() =>
        {
            if (siglip.IsReady)
            {
                semantic.EnsureImages(siglip.ModelId, siglip.Dim);
            }

            if (e5.IsReady)
            {
                semantic.EnsureChunks(e5.ModelId, e5.Dim);
            }

            search.WarmUp();
            sp.GetRequiredService<LlmQueryPlanner>().WarmUp();
        });

        System.Diagnostics.Process.GetCurrentProcess().PriorityClass = System.Diagnostics.ProcessPriorityClass.BelowNormal;
        indexer.Start();
        if (!runtime.IsDev)
        {
            sp.GetRequiredService<Updater>().Start(app.Lifetime.ApplicationStopping);
        }

        StartupRegistration.Apply(settings.Current.StartAtLogin);
        settings.Changed += cfg => StartupRegistration.Apply(cfg.StartAtLogin);
    }

    private static bool IsPortFree(int port)
    {
        try
        {
            using var l = new System.Net.Sockets.TcpListener(IPAddress.Loopback, port);
            l.Start();
            l.Stop();
            return true;
        }
        catch (System.Net.Sockets.SocketException)
        {
            return false;
        }
    }
}
