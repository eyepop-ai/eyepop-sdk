using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Threading.Channels;
using EyePop.Protocol;

namespace EyePop.Shell;

/// <summary>The messages of one source of a Pipeline, buffered until the reader takes them.</summary>
internal sealed class RunFeed(string id, ReadDemand demand, Handlers handlers, Action stop) : IRunFeed
{
    internal const int BufferLimit = 256;

    // Unbounded because the Pipeline's own queued, reconnecting and reconnected messages can pass BufferLimit.
    // A list, not a channel, so that an unread retrying message can be taken out of the middle. It is its own lock.
    private readonly LinkedList<RunMessage> _queue = new();
    // Holds at most one wake-up: the reader takes it before it empties the queue, so no message is left behind.
    private readonly Channel<bool> _arrived = Channel.CreateBounded<bool>(new BoundedChannelOptions(1) { SingleReader = true, FullMode = BoundedChannelFullMode.DropWrite });
    private LinkedListNode<RunMessage>? _retrying;
    private int _abandoned;

    public string Id => id;

    public int Buffered
    {
        get
        {
            lock (_queue)
            {
                return _queue.Count;
            }
        }
    }

    public bool Full => !Abandoned && Buffered >= BufferLimit;

    private bool Abandoned => Volatile.Read(ref _abandoned) == 1;

    public async IAsyncEnumerable<RunMessage> Read([EnumeratorCancellation] CancellationToken ct)
    {
        demand.BeginPull();
        try
        {
            while (await _arrived.Reader.WaitToReadAsync(ct).ConfigureAwait(false))
            {
                _arrived.Reader.TryRead(out _);
                while (TryTake(out var message))
                {
                    ct.ThrowIfCancellationRequested();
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
        lock (_queue)
        {
            if (message is RetryingMessage)
            {
                // Only the newest is worth reading, and a camera that keeps failing would fill an unread Run with them.
                if (_retrying?.List is not null)
                {
                    _queue.Remove(_retrying);
                }
                _retrying = _queue.AddLast(message);
            }
            else
            {
                _queue.AddLast(message);
            }
        }
        _arrived.Writer.TryWrite(true);
    }

    public void Complete(Exception? error) => _arrived.Writer.TryComplete(error);

    private bool TryTake([NotNullWhen(true)] out RunMessage? message)
    {
        bool madeRoom;
        lock (_queue)
        {
            message = _queue.First?.Value;
            if (message is null)
            {
                return false;
            }
            _queue.RemoveFirst();
            madeRoom = _queue.Count == BufferLimit - 1;
        }
        if (madeRoom)
        {
            demand.Signal();
        }
        return true;
    }

    // An unread Run would fill to the limit and stall every other Run. Its end is still processed.
    private void Abandon()
    {
        Volatile.Write(ref _abandoned, 1);
        demand.Signal();
    }
}
