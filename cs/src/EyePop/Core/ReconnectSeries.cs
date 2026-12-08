namespace EyePop.Core;

internal sealed record ReconnectSeries
{
    public int Attempt { get; init; }

    /// <summary>Start of the failure series, for the give-up limit. Only <see cref="Settings.HealthyDuration"/> of health ends it, not an open socket.</summary>
    public TimeSpan? ReconnectingSince { get; init; }

    /// <summary>Null while a resend waits out its delay.</summary>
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
