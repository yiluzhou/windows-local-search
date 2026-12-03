namespace LocalSearch.Indexing.Pipeline;

/// <summary>A broadcast "new work may be available" signal that idle workers await.</summary>
public sealed class WorkSignal
{
    private TaskCompletionSource _tcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Lock _gate = new();

    public void Pulse()
    {
        TaskCompletionSource old;
        lock (_gate)
        {
            old = _tcs;
            _tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        old.TrySetResult();
    }

    public async Task WaitAsync(TimeSpan timeout, CancellationToken ct)
    {
        Task t;
        lock (_gate)
        {
            t = _tcs.Task;
        }

        try
        {
            await t.WaitAsync(timeout, ct).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
        }
    }
}
