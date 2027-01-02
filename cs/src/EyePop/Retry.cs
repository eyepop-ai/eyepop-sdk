namespace EyePop;

internal static class Retry
{
    private static readonly TimeSpan LongestTry = TimeSpan.FromMinutes(3);
    private static readonly TimeSpan FirstWaitUpTo = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan LongestWait = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan NotYetRecordedTimeout = TimeSpan.FromSeconds(30);

    public static Task<T> RunAsync<T>(
        Func<CancellationToken, Task<T>> attempt,
        TimeSpan timeout,
        Dependencies dependencies,
        Func<Status, CancellationToken, ValueTask> reportRetryingAsync,
        CancellationToken cancellationToken)
    {
        Func<CancellationToken, Task<T>> limitedAttempt =
            runCancellation => TryOnceAsync(attempt, timeout, dependencies.TimeProvider, runCancellation);
        return RunSelfTimedTriesAsync(
            limitedAttempt, timeout, dependencies, () => true, reportRetryingAsync, cancellationToken);
    }

    public static async Task<T> RunSelfTimedTriesAsync<T>(
        Func<CancellationToken, Task<T>> attempt,
        TimeSpan timeout,
        Dependencies dependencies,
        Func<bool> canTryAgain,
        Func<Status, CancellationToken, ValueTask> reportRetryingAsync,
        CancellationToken cancellationToken)
    {
        var timeProvider = dependencies.TimeProvider;
        var startedAt = timeProvider.GetTimestamp();
        for (var failures = 0; ; failures++)
        {
            try
            {
                return await attempt(cancellationToken).ConfigureAwait(false);
            }
            catch (EyePopException failure) when (IsTemporary(failure.Code) && canTryAgain())
            {
                var share = dependencies.Random.NextDouble();
                var wait = WaitBeforeNextTry(failures, share, failure.RetryAfter);
                var longest = failure.Code == ErrorCode.MediaNotYetAvailable && NotYetRecordedTimeout < timeout
                    ? NotYetRecordedTimeout
                    : timeout;
                if (timeProvider.GetElapsedTime(startedAt) + wait > longest)
                    throw;

                var retrying = new Status { State = StatusState.Retrying, Error = failure, RetryIn = wait };
                var waiting = Task.Delay(wait, timeProvider, cancellationToken);
                await reportRetryingAsync(retrying, cancellationToken).ConfigureAwait(false);
                await waiting.ConfigureAwait(false);
                if (timeProvider.GetElapsedTime(startedAt) > longest)
                    throw;
            }
        }
    }

    public static async Task<T> TryOnceAsync<T>(
        Func<CancellationToken, Task<T>> attempt,
        TimeSpan timeout,
        TimeProvider timeProvider,
        CancellationToken cancellationToken)
    {
        var tryTimeout = timeout < LongestTry ? timeout : LongestTry;
        using var deadline = new CancellationTokenSource(tryTimeout, timeProvider);
        using var tryCancellation = CancellationTokenSource.CreateLinkedTokenSource(deadline.Token, cancellationToken);
        try
        {
            return await attempt(tryCancellation.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException failure) when (!cancellationToken.IsCancellationRequested)
        {
            throw new EyePopException(ErrorCode.TimedOut, innerException: failure);
        }
    }

    public static async Task FirstOfAsync(CancellationToken cancellationToken, params Task[] awaited)
    {
        var first = await Task.WhenAny(awaited).WaitAsync(cancellationToken).ConfigureAwait(false);
        await first.ConfigureAwait(false);
    }

    public static Task TryOnceFirstOfAsync(
        TimeSpan timeout, TimeProvider timeProvider, CancellationToken cancellationToken, params Task[] awaited) =>
        TryOnceAsync(
            async tryCancellation =>
            {
                await FirstOfAsync(tryCancellation, awaited).ConfigureAwait(false);
                return true;
            },
            timeout,
            timeProvider,
            cancellationToken);

    private static TimeSpan WaitBeforeNextTry(int failures, double share, TimeSpan retryAfter)
    {
        var doubled = FirstWaitUpTo.TotalSeconds * Math.Pow(2, failures);
        var upTo = Math.Min(doubled, LongestWait.TotalSeconds);
        var randomWait = TimeSpan.FromSeconds(share * upTo);
        return randomWait > retryAfter ? randomWait : retryAfter;
    }

    private static bool IsTemporary(string code) => code is
        ErrorCode.ConnectionFailed or
        ErrorCode.TimedOut or
        ErrorCode.RateLimited or
        ErrorCode.QueueFull or
        ErrorCode.InternalError or
        ErrorCode.Overloaded or
        ErrorCode.ShuttingDown or
        ErrorCode.PipelineStartFailed or
        ErrorCode.PipelineStopped or
        ErrorCode.SourceTimeout or
        ErrorCode.AssetUnavailable or
        ErrorCode.DatasetUnavailable or
        ErrorCode.MediaNotYetAvailable or
        ErrorCode.MediaCacheUnreachable or
        ErrorCode.ExtractionFailed or
        ErrorCode.SegmentBusy or
        ErrorCode.DiskFull;
}
