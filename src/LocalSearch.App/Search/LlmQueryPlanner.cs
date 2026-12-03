using System.Diagnostics;
using System.Text.Json;
using LocalSearch.AI.Llm;
using LocalSearch.AI.Models;
using LocalSearch.Core;
using LocalSearch.Core.Query;

namespace LocalSearch.App.Search;

/// <summary>
/// Host side of the optional LLM planner. The model runs in a child process
/// (<c>LocalSearch.exe --planner-worker</c>) so a native crash can never take down the app.
/// One request at a time, 20 s timeout, falls back to the rule plan on any failure.
/// </summary>
public sealed partial class LlmQueryPlanner : IQueryPlanner, IDisposable
{
    private readonly ModelManager _models;
    private readonly SettingsStore _settings;
    private readonly ILogger<LlmQueryPlanner> _log;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, QueryPlan> _cache = new(StringComparer.Ordinal);
    private Process? _worker;
    private string? _workerModel;

    public LlmQueryPlanner(ModelManager models, SettingsStore settings, ILogger<LlmQueryPlanner> log)
    {
        _models = models;
        _settings = settings;
        _log = log;
    }

    public bool IsReady => _settings.Current.PlannerEnabled && SelectedPack() is not null;

    /// <summary>The configured model, or the best installed one (Smart if the PC has ≥ 12 GB RAM).</summary>
    public ModelPack? SelectedPack()
    {
        var installed = new[] { ModelCatalog.PlannerSmart, ModelCatalog.PlannerLite }.Where(_models.IsInstalled).ToList();
        if (installed.Count == 0)
        {
            return null;
        }

        if (_settings.Current.PlannerModel is { } id && installed.FirstOrDefault(p => p.Id == id) is { } chosen)
        {
            return chosen;
        }

        var ramGb = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes / (1024.0 * 1024 * 1024);
        return ramGb >= 12 && installed.Contains(ModelCatalog.PlannerSmart) ? ModelCatalog.PlannerSmart : installed[0];
    }

    public async Task<QueryPlan?> RefineAsync(string query, QueryPlan rulePlan, CancellationToken ct)
    {
        var pack = SelectedPack();
        if (pack is null || string.IsNullOrWhiteSpace(query))
        {
            return null;
        }

        var cacheKey = pack.Id + "|" + DateTime.Now.ToString("yyyyMMdd", System.Globalization.CultureInfo.InvariantCulture) + "|" + query.Trim();
        if (_cache.TryGetValue(cacheKey, out var cached))
        {
            return cached;
        }

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_cache.TryGetValue(cacheKey, out cached))
            {
                return cached;
            }

            var worker = await EnsureWorkerAsync(pack, ct).ConfigureAwait(false);
            var request = JsonSerializer.Serialize(new { q = query, today = DateTime.Now.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture) });
            await worker.StandardInput.WriteLineAsync(request.AsMemory(), ct).ConfigureAwait(false);
            await worker.StandardInput.FlushAsync(ct).ConfigureAwait(false);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(30));
            var line = await ReadProtocolLineAsync(worker, timeout.Token).ConfigureAwait(false);
            if (line is null)
            {
                Kill();
                return null;
            }

            using var doc = JsonDocument.Parse(line);
            if (!doc.RootElement.TryGetProperty("plan", out var planText) || planText.ValueKind != JsonValueKind.String)
            {
                return null;
            }

            var plan = PlanJson.Merge(planText.GetString()!, rulePlan);
            if (plan is not null)
            {
                if (_cache.Count > 128)
                {
                    _cache.Clear();
                }

                _cache[cacheKey] = plan;
            }

            LogPlanned(_log, doc.RootElement.TryGetProperty("ms", out var ms) ? ms.GetDouble() : 0);
            return plan;
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException or JsonException or InvalidOperationException)
        {
            LogFailed(_log, ex.GetType().Name);
            Kill();
            return null;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Starts the worker ahead of the first query (model load + prompt evaluation take a while).</summary>
    public void WarmUp()
    {
        if (!IsReady || SelectedPack() is not { } pack)
        {
            return;
        }

        _ = Task.Run(async () =>
        {
            await _gate.WaitAsync().ConfigureAwait(false);
            try
            {
                await EnsureWorkerAsync(pack, CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is OperationCanceledException or IOException or InvalidOperationException)
            {
                LogFailed(_log, ex.GetType().Name);
                Kill();
            }
            finally
            {
                _gate.Release();
            }
        });
    }

    private static async Task<string?> ReadProtocolLineAsync(Process worker, CancellationToken ct)
    {
        while (true)
        {
            var line = await worker.StandardOutput.ReadLineAsync(ct).ConfigureAwait(false);
            if (line is null || line.StartsWith('{'))
            {
                return line;
            }
        }
    }

    private async Task<Process> EnsureWorkerAsync(ModelPack pack, CancellationToken ct)
    {
        if (_worker is { HasExited: false } && _workerModel == pack.Id)
        {
            return _worker;
        }

        var worker = StartWorker(pack);
        using var ready = CancellationTokenSource.CreateLinkedTokenSource(ct);
        ready.CancelAfter(TimeSpan.FromMinutes(3));
        var line = await ReadProtocolLineAsync(worker, ready.Token).ConfigureAwait(false);
        if (line is null || !line.Contains("ready", StringComparison.Ordinal))
        {
            Kill();
            throw new InvalidOperationException("planner worker failed to start");
        }

        return worker;
    }

    private Process StartWorker(ModelPack pack)
    {
        Kill();
        var family = pack == ModelCatalog.PlannerLite ? TemplateFamily.MiniCpm : TemplateFamily.Qwen35;
        var model = Path.Combine(_models.DirectoryFor(pack.Id), pack.Files[0].Name);
        var threads = Math.Clamp(Environment.ProcessorCount / 2, 2, 8);
        var psi = new ProcessStartInfo(Environment.ProcessPath!)
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = false,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        psi.ArgumentList.Add("--planner-worker");
        psi.ArgumentList.Add(model);
        psi.ArgumentList.Add(family.ToString());
        psi.ArgumentList.Add(threads.ToString(System.Globalization.CultureInfo.InvariantCulture));
        _worker = Process.Start(psi) ?? throw new InvalidOperationException("planner worker did not start");
        _workerModel = pack.Id;
        return _worker;
    }

    private void Kill()
    {
        try
        {
            if (_worker is { HasExited: false })
            {
                _worker.Kill();
            }
        }
        catch (InvalidOperationException)
        {
        }

        _worker?.Dispose();
        _worker = null;
    }

    public void Dispose()
    {
        Kill();
        _gate.Dispose();
    }

    /// <summary>Entry point of the worker process: JSON lines in, JSON lines out.</summary>
    public static int RunWorker(string[] args)
    {
        if (args.Length < 4)
        {
            return 2;
        }

        var family = Enum.Parse<TemplateFamily>(args[2]);
        var threads = int.Parse(args[3], System.Globalization.CultureInfo.InvariantCulture);
        using var engine = new PlannerEngine(args[1], family, threads);
        engine.Warm(DateOnly.FromDateTime(DateTime.Now));
        Console.Out.WriteLine("{\"ready\":true}");
        Console.Out.Flush();
        string? line;
        while ((line = Console.In.ReadLine()) is not null)
        {
            var sw = Stopwatch.StartNew();
            string plan;
            try
            {
                using var doc = JsonDocument.Parse(line);
                var q = doc.RootElement.GetProperty("q").GetString() ?? string.Empty;
                var today = DateOnly.Parse(doc.RootElement.GetProperty("today").GetString()!, System.Globalization.CultureInfo.InvariantCulture);
                plan = engine.Plan(q, today, CancellationToken.None);
            }
            catch (Exception ex) when (ex is JsonException or FormatException or InvalidOperationException or KeyNotFoundException)
            {
                plan = string.Empty;
            }

            Console.Out.WriteLine(JsonSerializer.Serialize(new { plan, ms = sw.Elapsed.TotalMilliseconds }));
            Console.Out.Flush();
        }

        return 0;
    }

    [LoggerMessage(1301, LogLevel.Information, "LLM planner refined a query in {Ms:0} ms")]
    private static partial void LogPlanned(ILogger log, double ms);

    [LoggerMessage(1302, LogLevel.Warning, "LLM planner failed ({Error}); using the rule plan")]
    private static partial void LogFailed(ILogger log, string error);
}
