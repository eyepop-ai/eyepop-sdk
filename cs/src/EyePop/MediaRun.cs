namespace EyePop;

internal sealed class MediaRun(
    Media media,
    object source,
    Connection connection,
    Settings settings,
    Dependencies dependencies,
    Func<RunEvent, CancellationToken, ValueTask> reportAsync)
{
    private const string SourceId = "source-1";

    private readonly UploadedMedia? uploadedMedia = UploadedMedia.Of(media, dependencies.OpenFile);
    private Playback playback = Playback.New;

    public long? DroppedFrames => Playback.EndOf(playback).DroppedFrames;

    public async Task<RunEnd> PlayToEndAsync(CancellationToken stop)
    {
        try
        {
            var playingSource = SourceAddress.IsLivestream(media) ? PlayLivestreamAsync(stop) : PlayVideoAsync(stop);
            await playingSource.ConfigureAwait(false);
            return Playback.EndOf(playback);
        }
        finally
        {
            _ = connection.CloseAsync();
        }
    }

    private async Task PlayVideoAsync(CancellationToken stop)
    {
        var startedSource = await Retry.RunSelfTimedTriesAsync(
            StartAsync,
            settings.Timeout,
            dependencies,
            CanTryAgain,
            reportAsync,
            stop).ConfigureAwait(false);
        await EndAsync(startedSource).ConfigureAwait(false);
    }

    private Task<bool> PlayLivestreamAsync(CancellationToken stop) =>
        Retry.RunSelfTimedTriesAsync(
            async _ =>
            {
                var startedSource = await StartAsync(stop).ConfigureAwait(false);
                await EndAsync(startedSource).ConfigureAwait(false);
                return true;
            },
            TimeSpan.MaxValue,
            dependencies,
            CanTryAgain,
            reportAsync,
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
                await Retry.FirstOfAsync(stop, started.Task, uploading, ended).ConfigureAwait(false);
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
            return SetSource.For(SourceId, media) with { Url = media.Address };

        var upload = new SetSourceUpload { ContentType = uploadedMedia.ContentType };
        return SetSource.For(SourceId, media) with { Upload = upload };
    }

    private static async Task SourceEndedAsync(Task answersEnded, Task uploading)
    {
        var first = await Task.WhenAny(answersEnded, uploading).ConfigureAwait(false);
        await first.ConfigureAwait(false);
        await answersEnded.ConfigureAwait(false);
    }

    private Task InOneTryAsync(CancellationToken stop, params Task[] awaited) =>
        Retry.TryOnceFirstOfAsync(settings.Timeout, dependencies.TimeProvider, stop, awaited);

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
        var uploadEvent = IUploadEvent.In(message);
        if (uploadEvent is not null)
            uploader?.Advance(uploadEvent);
        var step = Playback.OnMessage(playback, message, source);
        playback = step.Playback;
        if (message.Start is not null)
            started.TrySetResult();
        if (step.RunEvent is { } runEvent)
            await reportAsync(runEvent, askOver).ConfigureAwait(false);
        return message.End is not null;
    }

    private static void StopSource(PipelineSocket socket)
    {
        var stopSource = new StopSource { Type = StopSourceType.StopSource, Id = SourceId };
        socket.SendIfThereIsRoom(stopSource);
    }

    private sealed record StartedSource(PipelineSocket Socket, Task Ended, Uploader? Uploader);
}
