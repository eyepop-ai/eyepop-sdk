using System.Runtime.CompilerServices;
using System.Threading.Channels;

namespace EyePop;

internal sealed class RunStream(
    Func<Func<RunEvent, CancellationToken, ValueTask>, CancellationToken, Task<RunEnd>> playToEndAsync)
{
    private const int EventsWaitingToBeRead = 16;

    private readonly Channel<RunEvent> events = Channel.CreateBounded<RunEvent>(EventsWaitingToBeRead);
    private int looped;

    public async IAsyncEnumerable<RunEvent> PlayAsync([EnumeratorCancellation] CancellationToken cancellationToken)
    {
        if (Interlocked.Exchange(ref looped, 1) != 0)
            throw new InvalidOperationException("A stream can be looped only once.");
        cancellationToken.ThrowIfCancellationRequested();

        using var stopping = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var playing = PlayIntoEventsAsync(stopping.Token);
        try
        {
            while (await events.Reader.WaitToReadAsync(cancellationToken).ConfigureAwait(false))
            {
                if (events.Reader.TryRead(out var runEvent))
                    yield return runEvent;
            }
        }
        finally
        {
            await stopping.CancelAsync().ConfigureAwait(false);
            await playing.ConfigureAwait(false);
        }
    }

    private async Task PlayIntoEventsAsync(CancellationToken stop)
    {
        try
        {
            var runEnd = await playToEndAsync(events.Writer.WriteAsync, stop).ConfigureAwait(false);
            await events.Writer.WriteAsync(runEnd, stop).ConfigureAwait(false);
            events.Writer.Complete();
        }
        catch (Exception failure)
        {
            events.Writer.Complete(failure);
        }
    }
}
