namespace EyePop.Shell;

/// <summary>
/// Whether the socket should be read now, and a signal that wakes the read loop to ask again. Thread-safe: the pull
/// count and the signal have their own guard.
/// </summary>
/// <param name="backlog">How many commands wait for an answer, and whether a Job holds a full buffer. Called without the guard held.</param>
internal sealed class ReadDemand(Func<Backlog> backlog)
{
    private readonly object _gate = new();
    private int _pulling;
    private TaskCompletionSource _wake = NewWake();

    /// <summary>A Job is read: it wants messages.</summary>
    public void BeginPull()
    {
        lock (_gate)
        {
            _pulling++;
        }
        Signal();
    }

    public void EndPull()
    {
        lock (_gate)
        {
            _pulling--;
        }
        Signal();
    }

    /// <summary>Something that decides demand changed: wakes the read loop to ask again.</summary>
    public void Signal()
    {
        TaskCompletionSource woken;
        lock (_gate)
        {
            woken = _wake;
            _wake = NewWake();
        }
        woken.TrySetResult();
    }

    public async Task WaitUntilWanted(CancellationToken ct)
    {
        while (true)
        {
            // The signal is taken before the inputs are read, so a change after that wakes the next round.
            int pulling;
            Task changed;
            lock (_gate)
            {
                pulling = _pulling;
                changed = _wake.Task;
            }
            if (IsWanted(backlog(), pulling))
            {
                return;
            }
            await changed.WaitAsync(ct).ConfigureAwait(false);
        }
    }

    // The reader runs only while a Job is pulled or a command awaits its answer, and never while a Job
    // holds a full buffer.
    internal static bool IsWanted(Backlog backlog, int pulling) =>
        (backlog.Commands > 0 || pulling > 0) && !backlog.JobFull;

    private static TaskCompletionSource NewWake() => new(TaskCreationOptions.RunContinuationsAsynchronously);
}

/// <summary>What waits on the socket, apart from the Jobs being read.</summary>
internal readonly record struct Backlog(int Commands, bool JobFull);
