using System.Runtime.CompilerServices;
using EyePop.Protocol;
using EyePop.Shell;

namespace EyePop;

/// <summary>
/// One run of the Pipeline over one Source. Iterate it for the source's predictions, or call <see cref="Messages"/>
/// for every kind of message. It has one reader, and the Pipeline reads the socket only while a Run is read, so a slow
/// reader slows the server down, and a live source drops predictions instead. A loop over it that stops before the end cancels the Run.
/// </summary>
public sealed class Run : IAsyncEnumerable<Prediction>, IAsyncDisposable
{
    private readonly IRunFeed _feed;
    private int _taken;

    internal Run(IRunFeed feed) => _feed = feed;

    /// <summary>Identifies this Run within its Pipeline.</summary>
    public string Id => _feed.Id;

    /// <summary>
    /// Every message for this source, and the Pipeline's queued, retrying, reconnecting and reconnected messages. A Run holds at most one
    /// unread message of each of these types: retrying, reconnecting, reconnected, queued and start. A reader that falls
    /// behind gets only the newest of each. An end with reason error is delivered as a message and not thrown. When the Run
    /// fails, the enumeration throws an <see cref="EyePopException"/>, or the exception the caller's own upload stream or
    /// handler threw.
    /// </summary>
    /// <exception cref="InvalidOperationException">The Run is already being read: it has one reader.</exception>
    public IAsyncEnumerable<RunMessage> Messages()
    {
        TakeReader();
        return _feed.Read(default);
    }

    /// <summary>
    /// Every prediction of the source. Fails after the last prediction when the Run ends with an error or with end
    /// reason error, or with the exception the caller's own upload stream threw.
    /// </summary>
    /// <exception cref="InvalidOperationException">The Run is already being read: it has one reader.</exception>
    public IAsyncEnumerator<Prediction> GetAsyncEnumerator(CancellationToken cancellationToken = default)
    {
        TakeReader();
        return ReadPredictions(cancellationToken).GetAsyncEnumerator(cancellationToken);
    }

    /// <summary>
    /// Reads the Run to its end, for a program whose handlers do the work. It fails as iterating the Run does, and cancelling
    /// <paramref name="cancellationToken"/> cancels the Run.
    /// </summary>
    /// <param name="cancellationToken">Stops reading.</param>
    /// <exception cref="EyePopException">The Run ended with an error, or with end reason error.</exception>
    /// <exception cref="InvalidOperationException">The Run is already being read: it has one reader.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled.</exception>
    public async Task DrainAsync(CancellationToken cancellationToken = default)
    {
        await foreach (var _ in this.WithCancellation(cancellationToken).ConfigureAwait(false))
        {
        }
    }

    /// <summary>Stops the source. The Run ends with end reason stopped and no error, whatever happens afterwards.</summary>
    public void Cancel() => _feed.Cancel();

    /// <summary>
    /// Cancels the Run, as <see cref="Cancel"/> does, and stops reading it. A Run nobody reads stops holding up the others. For a Run of
    /// <see cref="Pipeline.RunOnce(Pop, Source, Config, IEnumerable{Handler})"/> it waits until the Pipeline has closed, and throws what an Event handler has thrown
    /// unless the reader already got a failure. It does not wait for an <see cref="OpenedEvent"/> handler that a cancelled reader left running.
    /// An <see cref="OperationCanceledException"/> a handler threw with the cancelled reader's token is that cancellation, not a failure, and is not thrown.
    /// A token linked to it is a different token, so that cancellation is still thrown.
    /// </summary>
    public ValueTask DisposeAsync() => _feed.DisposeAsync();

    private void TakeReader()
    {
        if (Interlocked.Exchange(ref _taken, 1) == 1)
        {
            throw new InvalidOperationException("a Run has one reader, and it is already being read");
        }
    }

    private async IAsyncEnumerable<Prediction> ReadPredictions([EnumeratorCancellation] CancellationToken ct)
    {
        EyePopException? failure = null;
        var messages = _feed.Read(ct).GetAsyncEnumerator(ct);
        try
        {
            while (failure is null && await messages.MoveNextAsync().ConfigureAwait(false))
            {
                if (messages.Current is PredictionMessage prediction)
                {
                    yield return prediction.Prediction;
                }
                else if (messages.Current is EndMessage { Reason: EndMessageReason.Error } end)
                {
                    failure = new EyePopException(ErrorKind.CommandRejected, end.Message ?? "the source ended with an error", errorCode: "end_error");
                }
            }
        }
        finally
        {
            try
            {
                await messages.DisposeAsync().ConfigureAwait(false);
            }
            catch when (failure is not null)
            {
                // The source's own error came first.
            }
        }
        if (failure is not null)
        {
            throw failure;
        }
    }
}
