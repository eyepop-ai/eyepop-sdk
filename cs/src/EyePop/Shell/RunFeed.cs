using System.Runtime.CompilerServices;
using System.Threading.Channels;
using EyePop.Protocol;

namespace EyePop.Shell;

/// <summary>The messages of one source of a Pipeline, buffered until the reader takes them.</summary>
internal sealed class RunFeed(string id, ReadDemand demand, Handlers handlers, Action stop) : IRunFeed
{
    internal const int BufferLimit = 256;

    // Unbounded because the Pipeline's own queued, retrying, reconnecting and reconnected messages can pass BufferLimit.
    private readonly Channel<RunMessage> _queue = Channel.CreateUnbounded<RunMessage>(new UnboundedChannelOptions { SingleReader = true });
    private int _buffered;
    private int _abandoned;

    public string Id => id;

    public int Buffered => Volatile.Read(ref _buffered);

    public bool Full => !Abandoned && Buffered >= BufferLimit;

    private bool Abandoned => Volatile.Read(ref _abandoned) == 1;

    public async IAsyncEnumerable<RunMessage> Read([EnumeratorCancellation] CancellationToken ct)
    {
        demand.BeginPull();
        try
        {
            while (await _queue.Reader.WaitToReadAsync(ct).ConfigureAwait(false))
            {
                while (_queue.Reader.TryRead(out var message))
                {
                    ct.ThrowIfCancellationRequested();
                    if (Interlocked.Decrement(ref _buffered) == BufferLimit - 1)
                    {
                        demand.Signal();
                    }
                    await handlers.Tell(message, id).ConfigureAwait(false);
                    yield return message;
                }
            }
        }
        finally
        {
            demand.EndPull();
            // A loop that stops early must not leave its source running: a live one would hold the Pipeline's one live slot.
            Cancel();
            Abandon();
        }
    }

    public void Cancel() => stop();

    public ValueTask DisposeAsync()
    {
        Cancel();
        Abandon();
        return default;
    }

    public void Enqueue(RunMessage message)
    {
        if (Abandoned)
        {
            return;
        }
        Interlocked.Increment(ref _buffered);
        _queue.Writer.TryWrite(message);
    }

    public void Complete(Exception? error) => _queue.Writer.TryComplete(error);

    // An unread Run would fill to the limit and stall every other Run. Its end is still processed.
    private void Abandon()
    {
        Volatile.Write(ref _abandoned, 1);
        demand.Signal();
    }
}
