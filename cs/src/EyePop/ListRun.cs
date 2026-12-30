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

    public static async Task<Result> PhotoItemAsync(Photo photo, Task<Result> sending)
    {
        try
        {
            return await sending.ConfigureAwait(false);
        }
        catch (EyePopException failure) when (!FailsEveryItem(failure.Code))
        {
            return new Result { Source = photo, Error = failure };
        }
    }

    public static async Task<ItemTotals> MediaItemAsync(
        Media media,
        Func<Func<RunEvent, CancellationToken, ValueTask>, Task<RunEnd>> playToEndAsync,
        Func<RunEvent, CancellationToken, ValueTask> reportAsync,
        CancellationToken cancellationToken)
    {
        Result? latestResult = null;
        EyePopException itemFailure;
        double computeUnits;
        try
        {
            var runEnd = await playToEndAsync((runEvent, reportOver) =>
            {
                latestResult = runEvent as Result ?? latestResult;
                return reportAsync(runEvent, reportOver);
            }).ConfigureAwait(false);
            if (runEnd.Reason != RunEndReason.Preempted || latestResult is not null)
                return new ItemTotals(runEnd.ComputeUnits, runEnd.DroppedFrames);
            itemFailure = new EyePopException(ErrorCode.Stopped);
            computeUnits = runEnd.ComputeUnits;
        }
        catch (EyePopException failure) when (!FailsEveryItem(failure.Code))
        {
            itemFailure = failure;
            computeUnits = latestResult?.ComputeUnits ?? 0;
        }
        var failedItem = new Result { Source = media, ComputeUnits = computeUnits, Error = itemFailure };
        await reportAsync(failedItem, cancellationToken).ConfigureAwait(false);
        return new ItemTotals(computeUnits);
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
