namespace EyePop.Core;

/// <summary>The failures and attempts since the Pipeline last connected from idle, for the backoff and the give-up limit.</summary>
internal sealed record ReconnectSeries
{
    public int Attempt { get; init; }

    /// <summary>
    /// When the current series of failures began, for the give-up limit. A socket that opens does not end the
    /// series: only 30 healthy seconds do.
    /// </summary>
    public TimeSpan? ReconnectingSince { get; init; }

    public TimeSpan? HealthySince { get; init; }
    public bool AfterFailure { get; init; }
    public bool UpgradeRetried { get; init; }

    public static ReconnectSeries Begin(TimeSpan now) => new() { ReconnectingSince = now };

    public ReconnectSeries Opened(TimeSpan now) => this with { HealthySince = now, UpgradeRetried = false };

    public ReconnectSeries Retried(int attempt) => this with { Attempt = attempt + 1, HealthySince = null };

    public ReconnectSeries Failed(int attempt, TimeSpan since) =>
        this with { Attempt = attempt + 1, ReconnectingSince = since, AfterFailure = true };

    public ReconnectSeries Recovered() => this with { AfterFailure = false };
}
