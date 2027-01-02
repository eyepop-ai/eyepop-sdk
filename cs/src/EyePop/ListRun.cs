namespace EyePop;

internal sealed class ListRun
{
    private readonly CancellationTokenSource stopping;
    private readonly CancellationToken appCancellation;
    private volatile bool anItemWorked;
    private EyePopException? failureOfEveryItem;

    private ListRun(CancellationTokenSource stopping, CancellationToken appCancellation)
    {
        this.stopping = stopping;
        this.appCancellation = appCancellation;
    }

    public CancellationToken ItemCancellation => stopping.Token;

    public static async Task<T[]> RunAllAsync<T>(
        IEnumerable<Func<ListRun, Task<T>>> items, CancellationToken cancellationToken)
    {
        var listedItems = items.ToArray();
        using var stopping = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var listRun = new ListRun(stopping, cancellationToken);
        var running = listedItems.Select(async item =>
        {
            try
            {
                return await item(listRun).ConfigureAwait(false);
            }
            catch
            {
                await stopping.CancelAsync().ConfigureAwait(false);
                throw;
            }
        }).ToArray();
        return await Task.WhenAll(running).ConfigureAwait(false);
    }

    public async Task<Result> PhotoItemAsync(
        Photo photo,
        Func<Func<Status, CancellationToken, ValueTask>, Task<Result>> sendAsync,
        Func<Status, CancellationToken, ValueTask> reportStatusAsync)
    {
        string? mediaId = null;
        try
        {
            var result = await sendAsync((status, reportOver) =>
            {
                mediaId = status.MediaId ?? mediaId;
                return reportStatusAsync(status, reportOver);
            }).ConfigureAwait(false);
            anItemWorked |= result.Error is null;
            return result;
        }
        catch (Exception failure)
        {
            var itemFailure = await FailureOfItemAsync(failure).ConfigureAwait(false);
            if (itemFailure is null)
                throw;
            return new Result { Source = photo, Error = itemFailure, MediaId = mediaId };
        }
    }

    public async Task<ItemTotals> MediaItemAsync(
        Media media,
        Func<Func<RunEvent, CancellationToken, ValueTask>, MediaRun> newMediaRun,
        Func<RunEvent, CancellationToken, ValueTask> reportAsync)
    {
        MediaRun? mediaRun = null;
        Result? latestResult = null;
        string? mediaId = null;
        EyePopException itemFailure;
        ItemTotals totals;
        try
        {
            mediaRun = newMediaRun((runEvent, reportOver) =>
            {
                if (runEvent is Result result)
                {
                    latestResult = result;
                    anItemWorked = true;
                }
                mediaId = (runEvent as Status)?.MediaId ?? mediaId;
                return reportAsync(runEvent, reportOver);
            });
            var runEnd = await mediaRun.PlayToEndAsync(ItemCancellation).ConfigureAwait(false);
            totals = new ItemTotals(runEnd.ComputeUnits, runEnd.DroppedFrames);
            if (runEnd.Reason != RunEndReason.Preempted || latestResult is not null)
                return totals;
            itemFailure = new EyePopException(ErrorCode.Stopped);
        }
        catch (Exception failure)
        {
            var failureOfThisItem = await FailureOfItemAsync(failure).ConfigureAwait(false);
            if (failureOfThisItem is null)
                throw;
            itemFailure = failureOfThisItem;
            totals = new ItemTotals(latestResult?.ComputeUnits ?? 0, mediaRun?.DroppedFrames);
        }
        var failedItem = new Result
        {
            Source = media,
            ComputeUnits = totals.ComputeUnits,
            Error = itemFailure,
            MediaId = mediaId,
        };
        await reportAsync(failedItem, appCancellation).ConfigureAwait(false);
        return totals;
    }

    // Null means the failure is not one item's to report: it ends the whole list.
    private async Task<EyePopException?> FailureOfItemAsync(Exception failure)
    {
        if (failure is OperationCanceledException && appCancellation.IsCancellationRequested)
            return null;
        if (failureOfEveryItem is { } earlier && failure is EyePopException or OperationCanceledException)
            return earlier;
        if (failure is not EyePopException eyePopFailure)
            return null;
        if (!FailsEveryItem(eyePopFailure.Code))
            return eyePopFailure;
        if (!anItemWorked)
            return null;

        Interlocked.CompareExchange(ref failureOfEveryItem, eyePopFailure, null);
        await stopping.CancelAsync().ConfigureAwait(false);
        return failureOfEveryItem;
    }

    private static bool FailsEveryItem(string code) => code is
        ErrorCode.MissingApiKey or
        ErrorCode.PipelineClosed or
        ErrorCode.Unauthorized or
        ErrorCode.Forbidden or
        ErrorCode.AccountRequired or
        ErrorCode.OriginNotAllowed or
        ErrorCode.InvalidPop or
        ErrorCode.UnsupportedPop or
        ErrorCode.AbilityUnavailable;
}

internal sealed record ItemTotals(double ComputeUnits, long? DroppedFrames = null);
