namespace EyePop;

internal sealed class PhotoSender(
    Connection connection, Settings settings, Dependencies dependencies, ListRun? listRun = null)
{
    private readonly Room room = new();
    private long photosSent;

    public async Task<Result> SendAsync(
        Photo photo, Func<Status, CancellationToken, ValueTask> reportStatusAsync, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var origin = await PhotoOrigin.ReadAsync(photo, dependencies.OpenFile, cancellationToken).ConfigureAwait(false);
        return await Retry.RunSelfTimedTriesAsync(
            runCancellation => room.SendWhenRoomAsync(
                () => TryAsync(photo, origin, reportStatusAsync, runCancellation), runCancellation),
            settings.Timeout,
            dependencies,
            () => true,
            reportStatusAsync,
            cancellationToken).ConfigureAwait(false);
    }

    // The list is told of a failure before the photo leaves the room, which wakes a photo waiting to be sent.
    private async Task<Result> TryAsync(
        Photo photo,
        PhotoOrigin origin,
        Func<Status, CancellationToken, ValueTask> reportStatusAsync,
        CancellationToken cancellationToken)
    {
        try
        {
            return await SendOnceAsync(photo, origin, reportStatusAsync, cancellationToken).ConfigureAwait(false);
        }
        catch (EyePopException failure)
        {
            listRun?.NoteFailure(failure);
            throw;
        }
    }

    private async Task<Result> SendOnceAsync(
        Photo photo,
        PhotoOrigin origin,
        Func<Status, CancellationToken, ValueTask> reportStatusAsync,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        listRun?.ThrowIfNoMorePhotosShouldBeSent();
        var socket = await Retry.TryOnceAsync(
            connection.SocketAsync, settings.Timeout, dependencies.TimeProvider, cancellationToken).ConfigureAwait(false);
        listRun?.ThrowIfNoMorePhotosShouldBeSent();
        var sourceId = $"photo-{Interlocked.Increment(ref photosSent)}";
        var setSource = SetSource.For(sourceId, photo) with
        {
            Url = origin.Url,
            AssetUuid = origin.AssetUuid,
            Upload = origin.Upload,
            Group = origin.Group,
        };
        var answer = PhotoAnswer.New;
        var answered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var tryOver = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var ended = socket.AskAsync(
            setSource,
            async (message, askOver) =>
            {
                answered.TrySetResult();
                answer = PhotoAnswer.Collect(answer, message);
                if (message.Prediction is not null || message.End is { Reason: Reason.Eos })
                    listRun?.ItemWorked();
                if (ServerStatus.StatusOf(message) is { } status)
                    await reportStatusAsync(status, askOver).ConfigureAwait(false);
                if (message.Start is not null)
                    started.TrySetResult();
                return message.End is not null;
            },
            origin.Media,
            tryOver.Token);
        try
        {
            await InOneTryAsync(cancellationToken, answered.Task, ended).ConfigureAwait(false);
            await Retry.FirstOfAsync(cancellationToken, started.Task, ended).ConfigureAwait(false);
            await InOneTryAsync(cancellationToken, ended).ConfigureAwait(false);
        }
        catch (Exception failure) when (
            failure is OperationCanceledException or EyePopException { Code: ErrorCode.TimedOut })
        {
            var stopSource = new StopSource { Type = StopSourceType.StopSource, Id = sourceId };
            socket.SendIfThereIsRoom(stopSource);
            throw;
        }
        catch (EyePopException failure) when (answer.EndedInError)
        {
            return answer.ToFailedResult(photo, failure);
        }
        finally
        {
            await tryOver.CancelAsync().ConfigureAwait(false);
        }
        return answer.ToResult(photo);
    }

    private Task InOneTryAsync(CancellationToken cancellationToken, params Task[] awaited) =>
        Retry.TryOnceFirstOfAsync(settings.Timeout, dependencies.TimeProvider, cancellationToken, awaited);
}
