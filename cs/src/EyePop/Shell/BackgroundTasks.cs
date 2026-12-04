using EyePop.Core;

namespace EyePop.Shell;

/// <summary>
/// The work a Pipeline runs in the background, and its lifetime: every task is waited for on close, and one that
/// crashes is reported to the core. Thread-safe: the task set has its own guard.
/// </summary>
internal sealed class BackgroundTasks(Post post, Action<Failure> failCurrentSocket)
{
    private readonly CancellationTokenSource _lifetime = new();
    private readonly HashSet<Task> _tasks = new();
    private bool _disposed;

    /// <summary>Cancelled when the Pipeline closes.</summary>
    public CancellationToken Lifetime => _lifetime.Token;

    public bool Cancelled => _lifetime.IsCancellationRequested;

    /// <summary>How many tasks run now. The soak test checks it stays flat across reconnects.</summary>
    public int Count
    {
        get
        {
            lock (_tasks)
            {
                return _tasks.Count;
            }
        }
    }

    public void Cancel() => _lifetime.Cancel();

    /// <summary>Starts work that <see cref="WhenAllEnded"/> waits for. The work never runs inside the caller's lock.</summary>
    /// <param name="work">What to run.</param>
    /// <param name="epoch">The one the object that produced the work carries (its Connect, Link or ReadUpload), so a bug the work throws late is not the next socket's failure. Null for work that belongs to no socket: its failure lands on whichever socket is current when it is reported.</param>
    public void Spawn(Func<Task> work, int? epoch)
    {
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task? task = null;
        task = Task.Run(async () =>
        {
            await start.Task.ConfigureAwait(false);
            try
            {
                await work().ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception) when (!Cancelled)
            {
                // A bug in a transport or a stream must not leave the Pipeline waiting on work that died.
                if (epoch is { } socket)
                {
                    post(new Input.Failed(socket, new Failure.Unexpected()));
                }
                else
                {
                    failCurrentSocket(new Failure.Unexpected());
                }
            }
            finally
            {
                lock (_tasks)
                {
                    _tasks.Remove(task!);
                }
            }
        });
        lock (_tasks)
        {
            _tasks.Add(task);
        }
        start.SetResult();
    }

    /// <summary>Waits until no task runs. Looped, because a task that was starting when the snapshot was taken is waited for by the next one.</summary>
    public async Task WhenAllEnded(CancellationToken ct)
    {
        while (true)
        {
            Task[] tasks;
            lock (_tasks)
            {
                tasks = _tasks.ToArray();
            }
            if (tasks.Length == 0)
            {
                return;
            }
            await Task.WhenAll(tasks).WaitAsync(ct).ConfigureAwait(false);
        }
    }

    public void Dispose()
    {
        lock (_tasks)
        {
            if (!_disposed)
            {
                _disposed = true;
                _lifetime.Dispose();
            }
        }
    }
}
