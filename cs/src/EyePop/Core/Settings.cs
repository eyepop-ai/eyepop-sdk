namespace EyePop.Core;

internal sealed record Settings
{
    public TimeSpan InitialDelay { get; init; } = TimeSpan.FromSeconds(1);
    public TimeSpan CapDelay { get; init; } = TimeSpan.FromSeconds(60);
    public TimeSpan HealthyDuration { get; init; } = TimeSpan.FromSeconds(30);
    public TimeSpan GiveUpDuration { get; init; } = TimeSpan.FromMinutes(15);

    /// <summary>Defaults to the server's own limit on open sources.</summary>
    public int WaitingLimit { get; init; } = 256;

    public TimeSpan WaitBound { get; init; } = TimeSpan.FromMinutes(15);

    public TimeSpan TokenMargin { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>Silence before the socket counts as dead. The step pings at half-way because the transport answers the server's pings itself.</summary>
    public TimeSpan Liveness { get; init; } = TimeSpan.FromSeconds(60);

    // One value for both: time spent reconnecting counts towards the wait bound, so a shorter bound would cut the limit short.
    public static Settings For(ResolvedConfig config) => new() { GiveUpDuration = config.GiveUpAfter, WaitBound = config.GiveUpAfter };
}
