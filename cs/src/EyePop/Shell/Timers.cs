using EyePop.Core;

namespace EyePop.Shell;

/// <summary>The timers the core armed, by id. Thread-safe: the table has its own guard.</summary>
internal sealed class Timers(TimeProvider time, BackgroundTasks tasks, Post post)
{
    private readonly Dictionary<int, CancellationTokenSource> _armed = new();

    /// <summary>Reports <see cref="Input.Elapsed"/> after the delay, unless it is cancelled first.</summary>
    public void Start(int id, TimeSpan delay)
    {
        var cts = CancellationTokenSource.CreateLinkedTokenSource(tasks.Lifetime);
        lock (_armed)
        {
            _armed[id] = cts;
        }
        // Created here, in the caller's step, so the delay counts from the moment the core asked for it.
        var wait = Task.Delay(delay, time, cts.Token);
        tasks.Spawn(() => Run(id, wait), epoch: null);
    }

    public void Cancel(int id)
    {
        if (Forget(id) is { } stopped)
        {
            stopped.Cancel();
            stopped.Dispose();
        }
    }

    // A timer the core cancelled can still reach here: its id is gone from the table, and the core ignores it too.
    private async Task Run(int id, Task wait)
    {
        await wait.ConfigureAwait(false);
        if (Forget(id) is { } fired)
        {
            fired.Dispose();
            post(new Input.Elapsed(id));
        }
    }

    private CancellationTokenSource? Forget(int id)
    {
        lock (_armed)
        {
            return _armed.Remove(id, out var cts) ? cts : null;
        }
    }
}
