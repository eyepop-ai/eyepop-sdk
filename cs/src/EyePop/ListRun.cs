namespace EyePop;

internal static class ListRun
{
    public static async Task<T[]> RunAllAsync<T>(
        IEnumerable<Func<CancellationToken, Task<T>>> items, CancellationToken cancellationToken)
    {
        var listedItems = items.ToArray();
        using var stopping = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var running = listedItems.Select(async item =>
        {
            try
            {
                return await item(stopping.Token).ConfigureAwait(false);
            }
            catch
            {
                await stopping.CancelAsync().ConfigureAwait(false);
                throw;
            }
        }).ToArray();
        return await Task.WhenAll(running).ConfigureAwait(false);
    }

    public static async Task<Result> PhotoItemAsync(
        Photo photo,
        Func<Func<Status, CancellationToken, ValueTask>, Task<Result>> sendAsync,
        Func<Status, CancellationToken, ValueTask> reportStatusAsync)
    {
        string? mediaId = null;
        try
        {
            return await sendAsync((status, reportOver) =>
            {
                mediaId = status.MediaId ?? mediaId;
                return reportStatusAsync(status, reportOver);
            }).ConfigureAwait(false);
        }
        catch (EyePopException failure) when (!FailsEveryItem(failure.Code))
        {
            return new Result { Source = photo, Error = failure, MediaId = mediaId };
        }
    }

    public static async Task<ItemTotals> MediaItemAsync(
        Media media,
        Func<Func<RunEvent, CancellationToken, ValueTask>, MediaRun> newMediaRun,
        Func<RunEvent, CancellationToken, ValueTask> reportAsync,
        CancellationToken cancellationToken)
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
                latestResult = runEvent as Result ?? latestResult;
                mediaId = (runEvent as Status)?.MediaId ?? mediaId;
                return reportAsync(runEvent, reportOver);
            });
            var runEnd = await mediaRun.PlayToEndAsync(cancellationToken).ConfigureAwait(false);
            totals = new ItemTotals(runEnd.ComputeUnits, runEnd.DroppedFrames);
            if (runEnd.Reason != RunEndReason.Preempted || latestResult is not null)
                return totals;
            itemFailure = new EyePopException(ErrorCode.Stopped);
        }
        catch (EyePopException failure) when (!FailsEveryItem(failure.Code))
        {
            itemFailure = failure;
            totals = new ItemTotals(latestResult?.ComputeUnits ?? 0, mediaRun?.DroppedFrames);
        }
        var failedItem = new Result
        {
            Source = media,
            ComputeUnits = totals.ComputeUnits,
            Error = itemFailure,
            MediaId = mediaId,
        };
        await reportAsync(failedItem, cancellationToken).ConfigureAwait(false);
        return totals;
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
