using EyePop.Core;

namespace EyePop.Shell;

/// <summary>The Pipeline's background work: waited for on close, and a crash is reported to the core. Thread-safe.</summary>
internal sealed class BackgroundTasks(Post post, Action<Failure> failCurrentSocket)
{
    private readonly CancellationTokenSource _lifetime = new();
    private readonly HashSet<Task> _tasks = new();
    private bool _disposed;

    public CancellationToken Lifetime => _lifetime.Token;

    public bool Cancelled => _lifetime.IsCancellationRequested;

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

    /// <summary>Starts work that <see cref="WhenAllEnded"/> waits for. A late failure is blamed on the socket of <paramref name="epoch"/>, not the next one; null for work tied to no socket.</summary>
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
