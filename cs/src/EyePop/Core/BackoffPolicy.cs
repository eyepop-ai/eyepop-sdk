namespace EyePop.Core;

internal static class BackoffPolicy
{
    public static TimeSpan Delay(int attempt, double random, Settings settings)
    {
        // Past 2^30 the exponent would overflow the ticks.
        var ceiling = TimeSpan.FromTicks((long)Math.Min(
            settings.CapDelay.Ticks,
            settings.InitialDelay.Ticks * Math.Pow(2, Math.Clamp(attempt, 0, 30))));
        return ceiling * Math.Clamp(random, 0.0, 1.0);
    }

    /// <summary>Backoff, or a Retry-After floor when longer; the floor is capped so a bad header cannot stall a Pipeline.</summary>
    public static TimeSpan Reconnect(int attempt, double random, TimeSpan? floor, Settings settings)
    {
        var capped = TimeSpan.FromTicks(Math.Min((floor ?? TimeSpan.Zero).Ticks, settings.CapDelay.Ticks));
        var jittered = Delay(attempt, random, settings);
        return capped > jittered ? capped : jittered;
    }

    /// <summary>Immediate for the first failure of a series only, so repeated failures do not hammer the server.</summary>
    public static TimeSpan ReconnectFirstAtOnce(int attempt, double random, TimeSpan? floor, Settings settings) =>
        attempt == 0 ? TimeSpan.Zero : Reconnect(attempt, random, floor, settings);
}
