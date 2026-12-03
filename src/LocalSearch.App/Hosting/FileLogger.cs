using System.Collections.Concurrent;
using System.Text;

namespace LocalSearch.App.Hosting;

/// <summary>Minimal rolling daily file logger (logs/app-yyyyMMdd.log, 7 days kept). Paths are not logged by design.</summary>
public sealed class FileLoggerProvider : ILoggerProvider
{
    private readonly string _dir;
    private readonly BlockingCollection<string> _queue = new(4096);
    private readonly Thread _writer;

    public FileLoggerProvider(string dir)
    {
        _dir = dir;
        Directory.CreateDirectory(dir);
        foreach (var old in Directory.EnumerateFiles(dir, "app-*.log").Where(f => File.GetLastWriteTimeUtc(f) < DateTime.UtcNow.AddDays(-7)))
        {
            try
            {
                File.Delete(old);
            }
            catch (IOException)
            {
            }
        }

        _writer = new Thread(WriteLoop) { IsBackground = true, Name = "file-logger" };
        _writer.Start();
    }

    public ILogger CreateLogger(string categoryName) => new FileLogger(categoryName, this);

    private void Enqueue(string line) => _queue.TryAdd(line);

    private void WriteLoop()
    {
        foreach (var line in _queue.GetConsumingEnumerable())
        {
            try
            {
                File.AppendAllText(Path.Combine(_dir, $"app-{DateTime.Now:yyyyMMdd}.log"), line, Encoding.UTF8);
            }
            catch (IOException)
            {
            }
        }
    }

    public void Dispose()
    {
        _queue.CompleteAdding();
        _writer.Join(TimeSpan.FromSeconds(2));
        _queue.Dispose();
    }

    private sealed class FileLogger(string category, FileLoggerProvider provider) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Information;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (!IsEnabled(logLevel))
            {
                return;
            }

            var cat = category.Length > 40 ? category[(category.LastIndexOf('.') + 1)..] : category;
            var sb = new StringBuilder();
            sb.Append(DateTime.Now.ToString("HH:mm:ss.fff", System.Globalization.CultureInfo.InvariantCulture)).Append(' ')
              .Append(logLevel.ToString()[..4].ToUpperInvariant()).Append(' ').Append(cat).Append('[').Append(eventId.Id).Append("] ")
              .Append(formatter(state, exception)).AppendLine();
            if (exception is not null)
            {
                sb.AppendLine(exception.ToString());
            }

            provider.Enqueue(sb.ToString());
        }
    }
}
