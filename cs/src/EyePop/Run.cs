using System.Runtime.CompilerServices;
using System.Threading.Channels;
using EyePop.Protocol;
using EyePop.Shell;

namespace EyePop;

/// <summary>
/// One run of the Pipeline over one Source. Iterate it for the source's predictions, or call <see cref="Messages"/>
/// for every message. It has one reader, and the Pipeline reads the socket only while a Run is read, so a slow
/// reader slows the server down. A loop over it that stops before the end cancels the Run.
/// </summary>
public sealed class Run : IAsyncEnumerable<Prediction>, IAsyncDisposable
{
    internal const int BufferLimit = 256;

    private readonly ReadDemand _demand;
    private readonly Action _stop;
    // Unbounded because the Pipeline's own queued, reconnecting and reconnected messages can pass BufferLimit.
    private readonly Channel<RunMessage> _queue = Channel.CreateUnbounded<RunMessage>(new UnboundedChannelOptions { SingleReader = true });
    private int _buffered;
    private int _taken;
    private int _abandoned;

    internal Run(string id, ReadDemand demand, Action stop)
    {
        _demand = demand;
        _stop = stop;
        Id = id;
    }

    /// <summary>Identifies this Run within its Pipeline.</summary>
    public string Id { get; }

    internal int Buffered => Volatile.Read(ref _buffered);

    internal bool Full => !Abandoned && Buffered >= BufferLimit;

    internal bool Abandoned => Volatile.Read(ref _abandoned) == 1;

    /// <summary>
    /// Every message for this source, and the Pipeline's reconnecting and reconnected messages. The enumeration fails with
    /// the exception the caller's own upload stream threw, not an <see cref="EyePopException"/>.
    /// </summary>
    /// <exception cref="InvalidOperationException">The Run is already being read: it has one reader.</exception>
    public IAsyncEnumerable<RunMessage> Messages()
    {
        TakeReader();
        return Read(default);
    }

    /// <summary>
    /// Every prediction of the source. Fails after the last prediction when the Run ends with an error or with end
    /// reason error, or with the exception the caller's own upload stream threw.
    /// </summary>
    /// <exception cref="InvalidOperationException">The Run is already being read: it has one reader.</exception>
    public IAsyncEnumerator<Prediction> GetAsyncEnumerator(CancellationToken ct = default)
    {
        TakeReader();
        return ReadPredictions(ct).GetAsyncEnumerator(ct);
    }

    /// <summary>Stops the source. The Run ends with end reason stopped and no error, whatever happens afterwards.</summary>
    public void Cancel() => _stop();

    /// <summary>Cancels the Run, as <see cref="Cancel"/> does, and stops reading it. A Run nobody reads stops holding up the others.</summary>
    public ValueTask DisposeAsync()
    {
        Cancel();
        Abandon();
        return default;
    }

    // An unread Run would fill to the limit and stall every other Run. Its end is still processed.
    private void Abandon()
    {
        Volatile.Write(ref _abandoned, 1);
        _demand.Signal();
    }

    private void TakeReader()
    {
        if (Interlocked.Exchange(ref _taken, 1) == 1)
        {
            throw new InvalidOperationException("a Run has one reader, and it is already being read");
        }
    }

    private async IAsyncEnumerable<RunMessage> Read([EnumeratorCancellation] CancellationToken ct)
    {
        _demand.BeginPull();
        try
        {
            while (await _queue.Reader.WaitToReadAsync(ct).ConfigureAwait(false))
            {
                while (_queue.Reader.TryRead(out var message))
                {
                    ct.ThrowIfCancellationRequested();
                    if (Interlocked.Decrement(ref _buffered) == BufferLimit - 1)
                    {
                        _demand.Signal();
                    }
                    yield return message;
                }
            }
        }
        finally
        {
            _demand.EndPull();
            // A loop that stops early must not leave its source running: a live one would hold the Pipeline's one live slot.
            Cancel();
            Abandon();
        }
    }

    private async IAsyncEnumerable<Prediction> ReadPredictions([EnumeratorCancellation] CancellationToken ct)
    {
        await foreach (var message in Read(ct).WithCancellation(ct).ConfigureAwait(false))
        {
            if (message is PredictionMessage prediction)
            {
                yield return prediction.Prediction;
            }
            else if (message is EndMessage { Reason: EndMessageReason.Error } end)
            {
                throw new EyePopException(ErrorKind.CommandRejected, end.Message ?? "the source ended with an error", error: "end_error");
            }
        }
    }

    internal void Enqueue(RunMessage message)
    {
        if (Abandoned)
        {
            return;
        }
        Interlocked.Increment(ref _buffered);
        _queue.Writer.TryWrite(message);
    }

    internal void Complete(Exception? error) => _queue.Writer.TryComplete(error);
}
