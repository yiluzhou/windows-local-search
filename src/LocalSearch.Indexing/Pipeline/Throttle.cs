using System.Collections.Concurrent;
using System.Runtime.InteropServices;

namespace LocalSearch.Indexing.Pipeline;

public enum CpuBudget
{
    Eco = 0,
    Balanced = 1,
    Max = 2,
}

/// <summary>Concurrency settings derived from the user's CPU budget and the machine's core count.</summary>
public sealed record WorkerPlan(int DecodeWorkers, int ExtractWorkers, int OnnxThreads, int ReadersPerVolume)
{
    public static WorkerPlan For(CpuBudget budget, int? logicalCores = null)
    {
        var cores = Math.Max(2, logicalCores ?? Environment.ProcessorCount);
        return budget switch
        {
            CpuBudget.Eco => new WorkerPlan(1, 1, Math.Max(1, cores / 8), 1),
            CpuBudget.Max => new WorkerPlan(Math.Max(2, cores / 2), Math.Max(2, cores / 4), Math.Max(2, cores / 2), 2),
            _ => new WorkerPlan(Math.Max(2, cores / 4), 2, Math.Max(2, cores / 4), 1),
        };
    }
}

/// <summary>Limits concurrent reads per volume so spinning disks aren't thrashed by random seeks.</summary>
public sealed class VolumeGate
{
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _gates = new(StringComparer.OrdinalIgnoreCase);

    public int PerVolume { get; set; } = 1;

    public async Task<IDisposable> EnterAsync(string path, CancellationToken ct)
    {
        var root = Path.GetPathRoot(path) ?? "?";
        var gate = _gates.GetOrAdd(root, _ => new SemaphoreSlim(PerVolume, PerVolume));
        await gate.WaitAsync(ct).ConfigureAwait(false);
        return new Releaser(gate);
    }

    private sealed class Releaser(SemaphoreSlim gate) : IDisposable
    {
        private int _done;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _done, 1) == 0)
            {
                gate.Release();
            }
        }
    }
}

/// <summary>Async pause switch for all indexing workers.</summary>
public sealed class PauseGate
{
    private volatile TaskCompletionSource _resumed = CreateCompleted();

    public bool IsPaused { get; private set; }

    public void Pause()
    {
        lock (this)
        {
            if (!IsPaused)
            {
                IsPaused = true;
                _resumed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            }
        }
    }

    public void Resume()
    {
        lock (this)
        {
            if (IsPaused)
            {
                IsPaused = false;
                _resumed.TrySetResult();
            }
        }
    }

    public Task WaitIfPausedAsync(CancellationToken ct) => IsPaused ? _resumed.Task.WaitAsync(ct) : Task.CompletedTask;

    private static TaskCompletionSource CreateCompleted()
    {
        var t = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        t.SetResult();
        return t;
    }
}

/// <summary>Puts the calling thread in background mode (lower CPU + I/O priority) on Windows.</summary>
internal static partial class BackgroundMode
{
    private const int ThreadModeBackgroundBegin = 0x00010000;
    private const int ThreadModeBackgroundEnd = 0x00020000;

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetThreadPriority(nint thread, int priority);

    [LibraryImport("kernel32.dll")]
    private static partial nint GetCurrentThread();

    public static void Enter()
    {
        if (OperatingSystem.IsWindows())
        {
            SetThreadPriority(GetCurrentThread(), ThreadModeBackgroundBegin);
        }
    }

    public static void Exit()
    {
        if (OperatingSystem.IsWindows())
        {
            SetThreadPriority(GetCurrentThread(), ThreadModeBackgroundEnd);
        }
    }
}
