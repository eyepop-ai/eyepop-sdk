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
    // Unbounded, but the Pipeline stops reading the socket while this holds BufferLimit messages: only the
    // Pipeline's own queued, reconnecting and reconnected messages can go past it, and they are few.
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

    /// <summary>Chosen by the SDK, numbered per Pipeline, unique for the Pipeline's life.</summary>
    public string Id { get; }

    internal int Buffered => Volatile.Read(ref _buffered);

    /// <summary>The buffer is at its limit and a reader may still come, so the Pipeline stops reading the socket.</summary>
    internal bool Full => !Abandoned && Buffered >= BufferLimit;

    /// <summary>Nobody will read this Run again: it buffers nothing more and holds nobody else up.</summary>
    internal bool Abandoned => Volatile.Read(ref _abandoned) == 1;

    /// <summary>
    /// That source's queued, start, prediction, dropped, usage and end, and the Pipeline's reconnecting and reconnected.
    /// The enumeration fails with the exception the caller's own upload stream threw, not an <see cref="EyePopException"/>.
    /// </summary>
    /// <exception cref="InvalidOperationException">The Run is already being read: it has one reader.</exception>
    public IAsyncEnumerable<RunMessage> Messages()
    {
        TakeReader();
        return Read(default);
    }

    /// <summary>
    /// Every prediction of the source, selected ones included. Fails after the last prediction when the Run
    /// ends with an error or with end reason error. When the caller's own upload stream failed, it fails with the
    /// exception that stream threw, not an <see cref="EyePopException"/>.
    /// </summary>
    /// <exception cref="InvalidOperationException">The Run is already being read: it has one reader.</exception>
    public IAsyncEnumerator<Prediction> GetAsyncEnumerator(CancellationToken ct = default)
    {
        TakeReader();
        return ReadPredictions(ct).GetAsyncEnumerator(ct);
    }

    /// <summary>
    /// Sends stopSource (a source not sent yet ends at once). The cancel decides the ending: end reason stopped and
    /// no error, even if the stream fails or the server reports another reason afterwards.
    /// </summary>
    public void Cancel() => _stop();

    /// <summary>Cancels the Run, as <see cref="Cancel"/> does, and stops reading it. A Run nobody reads stops holding up the others.</summary>
    public ValueTask DisposeAsync()
    {
        Cancel();
        Abandon();
        return default;
    }

    // A Run a caller walked away from would fill to the limit and stall the reader for every other Run.
    // Its end is still processed, so the source stops and its upload stream closes.
    private void Abandon()
    {
        Volatile.Write(ref _abandoned, 1);
        _demand.Signal();
    }

    // A second reader would see only part of the buffer, so it is refused at the call, not at the first read.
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
                    // A cancelled reader stops now, not after the buffer drains: up to 256 messages may be waiting.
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
            // A loop that breaks, throws or is cancelled must not leave its source running on the server: a live one would
            // hold the Pipeline's one live slot. After the end the source is closed already, and the cancel does nothing.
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
            else if (message is End { Reason: EndReason.Error } end)
            {
                throw new EyePopException(ErrorKind.CommandRejected, end.Message ?? "the source ended with an error", error: "end_error");
            }
        }
    }

    /// <summary>Buffers a message for the reader, unless nobody will read the Run again. Under the Pipeline's lock.</summary>
    internal void Enqueue(RunMessage message)
    {
        if (Abandoned)
        {
            return;
        }
        Interlocked.Increment(ref _buffered);
        _queue.Writer.TryWrite(message);
    }

    /// <summary>The outcome the core decided: the exception the Run ends with, or none. Under the Pipeline's lock.</summary>
    internal void Complete(Exception? error) => _queue.Writer.TryComplete(error);
}
