namespace EyePop.Core;

/// <summary>The supervision settings. Each default is the one the docs state.</summary>
internal sealed record Settings(
    TimeSpan? Initial = null,
    TimeSpan? Cap = null,
    TimeSpan? HealthyAfter = null,
    TimeSpan? GiveUpAfter = null,
    TimeSpan? RefreshWithin = null,
    TimeSpan? SilentAfter = null)
{
    public TimeSpan InitialDelay => Initial ?? TimeSpan.FromSeconds(1);
    public TimeSpan CapDelay => Cap ?? TimeSpan.FromSeconds(60);
    public TimeSpan HealthyDuration => HealthyAfter ?? TimeSpan.FromSeconds(30);
    public TimeSpan GiveUpDuration => GiveUpAfter ?? TimeSpan.FromMinutes(15);

    /// <summary>A token with less than this left is exchanged again before a connect.</summary>
    public TimeSpan TokenMargin => RefreshWithin ?? TimeSpan.FromSeconds(60);

    /// <summary>
    /// How long the shell may wait for a frame before the socket counts as dead. Half-way through, the step sends a ping of
    /// its own, because a client socket answers the server's pings inside the transport and a quiet healthy socket cannot
    /// be told from a dead one by waiting.
    /// </summary>
    public TimeSpan Liveness => SilentAfter ?? TimeSpan.FromSeconds(60);
}

internal static class BackoffPolicy
{
    /// <summary>Exponential with full jitter. <paramref name="random"/> is in [0, 1) and arrives as an argument so this stays pure.</summary>
    public static TimeSpan Delay(int attempt, double random, Settings? settings = null)
    {
        settings ??= new Settings();
        // 2^30 seconds is far past any cap; limiting the exponent keeps the multiplication finite.
        var ceiling = TimeSpan.FromTicks((long)Math.Min(
            settings.CapDelay.Ticks,
            settings.InitialDelay.Ticks * Math.Pow(2, Math.Clamp(attempt, 0, 30))));
        return ceiling * Math.Clamp(random, 0.0, 1.0);
    }

    /// <summary>
    /// The delay before a reconnect: <see cref="Delay"/>, or a Retry-After <paramref name="floor"/> when that is longer. The floor is capped
    /// at the backoff cap, so a hostile or mistaken header cannot stall a Pipeline. Reconnecting at once is for the first failure of a
    /// series only; an endless run of them would hammer the server.
    /// </summary>
    public static TimeSpan Reconnect(int attempt, double random, TimeSpan? floor, bool immediate, Settings? settings = null)
    {
        settings ??= new Settings();
        if (immediate && attempt == 0)
        {
            return TimeSpan.Zero;
        }
        var capped = TimeSpan.FromTicks(Math.Min((floor ?? TimeSpan.Zero).Ticks, settings.CapDelay.Ticks));
        var jittered = Delay(attempt, random, settings);
        return capped > jittered ? capped : jittered;
    }
}
