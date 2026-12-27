using System.Runtime.CompilerServices;
using System.Threading.Channels;

namespace EyePop;

internal sealed class MediaRun(
    Media media, object source, Connection connection, Settings settings, Dependencies dependencies)
{
    private const string SourceId = "source-1";
    private const int EventsWaitingToBeRead = 16;

    private readonly Channel<RunEvent> events = Channel.CreateBounded<RunEvent>(EventsWaitingToBeRead);
    private readonly UploadedMedia? uploadedMedia = UploadedMedia.Of(media, dependencies.OpenFile);
    private Playback playback = Playback.New;
    private int looped;

    public async IAsyncEnumerable<RunEvent> PlayAsync([EnumeratorCancellation] CancellationToken cancellationToken)
    {
        if (Interlocked.Exchange(ref looped, 1) != 0)
            throw new InvalidOperationException("A stream can be looped only once.");
        cancellationToken.ThrowIfCancellationRequested();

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
            _ = connection.CloseAsync();
        }
    }

    private ValueTask ReportRetryingAsync(Status retrying, CancellationToken stop) => events.Writer.WriteAsync(retrying, stop);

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
        var startedSource = await Retry.RunUnlimitedTriesAsync(
            StartAsync,
            settings.Timeout,
            dependencies,
            CanTryAgain,
            ReportRetryingAsync,
            stop).ConfigureAwait(false);
        await EndAsync(startedSource).ConfigureAwait(false);
    }

    private Task<bool> PlayLivestreamAsync(CancellationToken stop) =>
        Retry.RunUnlimitedTriesAsync(
            async _ =>
            {
                var startedSource = await StartAsync(stop).ConfigureAwait(false);
                await EndAsync(startedSource).ConfigureAwait(false);
                return true;
            },
            TimeSpan.MaxValue,
            dependencies,
            CanTryAgain,
            ReportRetryingAsync,
            stop);

    private bool CanTryAgain() => uploadedMedia?.CanBeSentAgain ?? true;

    private async Task<StartedSource> StartAsync(CancellationToken stop)
    {
        playback = Playback.OnDrop(playback);
        var uploader = uploadedMedia is null ? null : new Uploader(uploadedMedia, SourceId);
        try
        {
            var socket = await Retry.TryOnceAsync(
                connection.SocketAsync, settings.Timeout, dependencies.TimeProvider, stop).ConfigureAwait(false);
            var answered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var setSource = SetSourceCommand();
            var answersEnded = socket.AskAsync(
                setSource,
                (message, askOver) => ReceiveAsync(message, uploader, answered, started, askOver),
                media: null,
                stop);
            var uploading = uploader?.UploadAsync(socket) ?? Task.CompletedTask;
            var ended = SourceEndedAsync(answersEnded, uploading);
            try
            {
                await InOneTryAsync(stop, answered.Task, ended).ConfigureAwait(false);
                await FirstOfAsync(stop, started.Task, uploading, ended).ConfigureAwait(false);
                await InOneTryAsync(stop, started.Task, ended).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                StopSource(socket);
                throw;
            }
            catch (EyePopException failure) when (failure.Code == ErrorCode.TimedOut)
            {
                StopSource(socket);
                socket.Quit();
                throw;
            }
            return new StartedSource(socket, ended, uploader);
        }
        catch
        {
            if (uploader is not null)
                await uploader.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    private SetSource SetSourceCommand()
    {
        if (uploadedMedia is null)
            return new SetSource(media) { Id = SourceId, Url = media.Address };

        var upload = new SetSourceUpload { ContentType = uploadedMedia.ContentType };
        return new SetSource(media) { Id = SourceId, Upload = upload };
    }

    private static async Task SourceEndedAsync(Task answersEnded, Task uploading)
    {
        var first = await Task.WhenAny(answersEnded, uploading).ConfigureAwait(false);
        await first.ConfigureAwait(false);
        await answersEnded.ConfigureAwait(false);
    }

    private static async Task FirstOfAsync(CancellationToken cancellationToken, params Task[] awaited)
    {
        var first = await Task.WhenAny(awaited).WaitAsync(cancellationToken).ConfigureAwait(false);
        await first.ConfigureAwait(false);
    }

    private Task<bool> InOneTryAsync(CancellationToken stop, params Task[] awaited) =>
        Retry.TryOnceAsync(
            async tryCancellation =>
            {
                await FirstOfAsync(tryCancellation, awaited).ConfigureAwait(false);
                return true;
            },
            settings.Timeout,
            dependencies.TimeProvider,
            stop);

    private static async Task EndAsync(StartedSource startedSource)
    {
        await using var uploader = startedSource.Uploader;
        try
        {
            await startedSource.Ended.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            StopSource(startedSource.Socket);
            throw;
        }
    }

    private async ValueTask<bool> ReceiveAsync(
        Message message,
        Uploader? uploader,
        TaskCompletionSource answered,
        TaskCompletionSource started,
        CancellationToken askOver)
    {
        answered.TrySetResult();
        if (message is IUploadEvent uploadEvent)
            uploader?.Advance(uploadEvent);
        var step = Playback.OnMessage(playback, message, source);
        playback = step.Playback;
        if (step.RunEvent is { } runEvent)
            await events.Writer.WriteAsync(runEvent, askOver).ConfigureAwait(false);
        if (message is StartMessage)
            started.TrySetResult();
        return message is EndMessage;
    }

    private static void StopSource(PipelineSocket socket)
    {
        var stopSource = new StopSource { Id = SourceId };
        socket.SendIfThereIsRoom(stopSource);
    }

    private sealed record StartedSource(PipelineSocket Socket, Task Ended, Uploader? Uploader);
}
