namespace EyePop.Core;

/// <summary>The failures and attempts since the Pipeline last connected from idle, for the backoff and the give-up limit.</summary>
internal sealed record ReconnectSeries
{
    /// <summary>Failed attempts in this series, which set the next backoff.</summary>
    public int Attempt { get; init; }

    /// <summary>
    /// When the current series of failures began, for the give-up limit. A socket that opens does not end the
    /// series: only <see cref="Settings.HealthyDuration"/> of health does.
    /// </summary>
    public TimeSpan? ReconnectingSince { get; init; }

    /// <summary>Since when the open socket has served without a failure; read only while a socket is open. Null while a resend waits out its delay.</summary>
    public TimeSpan? HealthySince { get; init; }

    /// <summary>The connect in progress follows a failure, so its Runs are told they reconnected once it opens.</summary>
    public bool AfterFailure { get; init; }

    /// <summary>A refused upgrade was already retried with a new token; another refusal is final.</summary>
    public bool UpgradeRetried { get; init; }

    public static ReconnectSeries Begin(TimeSpan now) => new() { ReconnectingSince = now };

    public ReconnectSeries Opened(TimeSpan now) => this with { HealthySince = now, UpgradeRetried = false };

    public ReconnectSeries Retried(int attempt) => this with { Attempt = attempt + 1, HealthySince = null };

    public ReconnectSeries Failed(int attempt, TimeSpan since) =>
        this with { Attempt = attempt + 1, ReconnectingSince = since, AfterFailure = true };

    public ReconnectSeries Recovered() => this with { AfterFailure = false };
}
