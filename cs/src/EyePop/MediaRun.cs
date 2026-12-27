using System.Runtime.CompilerServices;
using System.Threading.Channels;

namespace EyePop;

internal sealed class MediaRun(
    Media media, object source, Connection connection, Settings settings, Dependencies dependencies) : IProgress<Status>
{
    private const string SourceId = "source-1";
    private const int EventsWaitingToBeRead = 16;

    private readonly Channel<RunEvent> events = Channel.CreateBounded<RunEvent>(EventsWaitingToBeRead);
    private Playback playback = Playback.New;
    private int looped;

    public async IAsyncEnumerable<RunEvent> PlayAsync([EnumeratorCancellation] CancellationToken cancellationToken)
    {
        if (Interlocked.Exchange(ref looped, 1) != 0)
            throw new InvalidOperationException("A stream can be looped only once.");
        cancellationToken.ThrowIfCancellationRequested();
        if (SourceAddress.IsPath(media.Address))
            throw new EyePopException(ErrorCode.PathUnsupported);

        using var stopping = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var playing = PlayToEndAsync(stopping.Token);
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
            // Not awaited: a socket that is still opening would hold up the cancellation. It quits once it has opened.
            _ = connection.CloseAsync();
        }
    }

    void IProgress<Status>.Report(Status status) => _ = events.Writer.WriteAsync(status).AsTask();

    private async Task PlayToEndAsync(CancellationToken stop)
    {
        try
        {
            var playingSource = SourceAddress.IsLivestream(media) ? PlayLivestreamAsync(stop) : PlayVideoAsync(stop);
            await playingSource.ConfigureAwait(false);
            var runEnd = Playback.EndOf(playback);
            await events.Writer.WriteAsync(runEnd, stop).ConfigureAwait(false);
            events.Writer.Complete();
        }
        catch (Exception failure)
        {
            events.Writer.Complete(failure);
        }
    }

    private async Task PlayVideoAsync(CancellationToken stop)
    {
        var startedSource = await Retry.RunAsync(
            tryCancellation => StartAsync(tryCancellation, stop),
            settings.Timeout,
            dependencies,
            this,
            stop).ConfigureAwait(false);
        await EndAsync(startedSource).ConfigureAwait(false);
    }

    private Task<bool> PlayLivestreamAsync(CancellationToken stop) =>
        Retry.RunAsync(
            async _ =>
            {
                var startedSource = await Retry.TryOnceAsync(
                    tryCancellation => StartAsync(tryCancellation, stop),
                    settings.Timeout,
                    dependencies.TimeProvider,
                    stop).ConfigureAwait(false);
                await EndAsync(startedSource).ConfigureAwait(false);
                return true;
            },
            TimeSpan.MaxValue,
            dependencies,
            this,
            stop);

    private async Task<StartedSource> StartAsync(CancellationToken tryCancellation, CancellationToken stop)
    {
        playback = Playback.OnDrop(playback);
        var socket = await connection.SocketAsync(tryCancellation).ConfigureAwait(false);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var setSource = new SetSource(media) { Id = SourceId, Url = media.Address };
        var ended = socket.AskAsync(
            setSource,
            (message, askOver) => ReceiveAsync(message, started, askOver),
            media: null,
            stop);
        try
        {
            var startedOrEnded = await Task.WhenAny(started.Task, ended).WaitAsync(tryCancellation).ConfigureAwait(false);
            await startedOrEnded.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            await StopSourceAsync(socket).ConfigureAwait(false);
            if (!stop.IsCancellationRequested)
                socket.Quit();
            throw;
        }
        return new StartedSource(socket, ended);
    }

    private static async Task EndAsync(StartedSource startedSource)
    {
        try
        {
            await startedSource.Ended.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            await StopSourceAsync(startedSource.Socket).ConfigureAwait(false);
            throw;
        }
    }

    private async ValueTask<bool> ReceiveAsync(Message message, TaskCompletionSource started, CancellationToken askOver)
    {
        var step = Playback.OnMessage(playback, message, source);
        playback = step.Playback;
        if (step.RunEvent is { } runEvent)
            await events.Writer.WriteAsync(runEvent, askOver).ConfigureAwait(false);
        if (message is StartMessage)
            started.TrySetResult();
        return message is EndMessage;
    }

    private static async Task StopSourceAsync(PipelineSocket socket)
    {
        var stopSource = new StopSource { Id = SourceId };
        try
        {
            await socket.SendAsync(stopSource, media: null, CancellationToken.None).ConfigureAwait(false);
        }
        catch (EyePopException)
        {
        }
    }

    private sealed record StartedSource(PipelineSocket Socket, Task Ended);
}
