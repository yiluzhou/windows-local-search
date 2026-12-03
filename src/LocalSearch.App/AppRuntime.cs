namespace LocalSearch.App;

/// <summary>Process-wide runtime facts (port, mode, version).</summary>
public sealed class AppRuntime
{
    public AppRuntime(bool isDev, bool noWindow)
    {
        IsDev = isDev;
        NoWindow = noWindow;
        Version = typeof(AppRuntime).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";
    }

    public int Port { get; set; }

    public bool IsDev { get; }

    public bool NoWindow { get; }

    public string Version { get; }

    public string BaseUrl => $"http://127.0.0.1:{Port}";
}
