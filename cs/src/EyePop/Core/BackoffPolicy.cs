namespace EyePop.Core;

internal static class BackoffPolicy
{
    /// <summary>Exponential with full jitter. <paramref name="random"/> is in [0, 1) and arrives as an argument so this stays pure.</summary>
    public static TimeSpan Delay(int attempt, double random, Settings settings)
    {
        // 2^30 seconds is far past any cap; limiting the exponent keeps the multiplication finite.
        var ceiling = TimeSpan.FromTicks((long)Math.Min(
            settings.CapDelay.Ticks,
            settings.InitialDelay.Ticks * Math.Pow(2, Math.Clamp(attempt, 0, 30))));
        return ceiling * Math.Clamp(random, 0.0, 1.0);
    }

    /// <summary>
    /// The delay before a reconnect: <see cref="Delay"/>, or a Retry-After <paramref name="floor"/> when that is longer. The floor is capped
    /// at the backoff cap, so a hostile or mistaken header cannot stall a Pipeline.
    /// </summary>
    public static TimeSpan Reconnect(int attempt, double random, TimeSpan? floor, Settings settings)
    {
        var capped = TimeSpan.FromTicks(Math.Min((floor ?? TimeSpan.Zero).Ticks, settings.CapDelay.Ticks));
        var jittered = Delay(attempt, random, settings);
        return capped > jittered ? capped : jittered;
    }

    /// <summary>Like <see cref="Reconnect"/>, but at once for the first failure of a series only; an endless run of them would hammer the server.</summary>
    public static TimeSpan ReconnectFirstAtOnce(int attempt, double random, TimeSpan? floor, Settings settings) =>
        attempt == 0 ? TimeSpan.Zero : Reconnect(attempt, random, floor, settings);
}
