using System.Text.Json;
using System.Text.Json.Serialization;
using LocalSearch.Indexing.Pipeline;
using LocalSearch.Storage;

namespace LocalSearch.App;

public sealed class AppPaths
{
    public AppPaths(string? overrideDir = null)
    {
        DataDir = overrideDir
            ?? Environment.GetEnvironmentVariable("LOCALSEARCH_HOME")
            ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LocalSearch");
        Directory.CreateDirectory(DataDir);
        Directory.CreateDirectory(ModelsDir);
        Directory.CreateDirectory(LogsDir);
    }

    public string DataDir { get; }

    public string ModelsDir => Environment.GetEnvironmentVariable("LOCALSEARCH_MODELS") ?? Path.Combine(DataDir, "models");

    public string LogsDir => Path.Combine(DataDir, "logs");

    public string WebViewDir => Path.Combine(DataDir, "webview");
}

/// <summary>User preferences (persisted as JSON in catalog.db settings, key "app").</summary>
public sealed record AppSettings
{
    [JsonConverter(typeof(JsonStringEnumConverter<CpuBudget>))]
    public CpuBudget CpuBudget { get; init; } = CpuBudget.Balanced;

    public bool OcrEnabled { get; init; } = true;

    public bool CaptionsEnabled { get; init; }

    public bool PlannerEnabled { get; init; }

    public string? PlannerModel { get; init; }

    public bool CloseToTray { get; init; } = true;

    public bool StartAtLogin { get; init; }

    public string Hotkey { get; init; } = "Ctrl+Alt+Space";

    public bool OnboardingDone { get; init; }

    public string Language { get; init; } = "auto";

    public bool SaveHistory { get; init; } = true;
}

public sealed class SettingsStore
{
    private const string Key = "app";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly Catalog _catalog;
    private AppSettings _current;

    public SettingsStore(Catalog catalog)
    {
        _catalog = catalog;
        var raw = catalog.GetSetting(Key);
        _current = raw is null ? new AppSettings() : JsonSerializer.Deserialize<AppSettings>(raw, Json) ?? new AppSettings();
    }

    public event Action<AppSettings>? Changed;

    public AppSettings Current => _current;

    public async Task<AppSettings> UpdateAsync(Func<AppSettings, AppSettings> change)
    {
        ArgumentNullException.ThrowIfNull(change);
        var next = change(_current);
        await _catalog.SetSettingAsync(Key, JsonSerializer.Serialize(next, Json)).ConfigureAwait(false);
        _current = next;
        Changed?.Invoke(next);
        return next;
    }
}
