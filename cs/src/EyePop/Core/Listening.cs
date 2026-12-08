namespace EyePop.Core;

internal sealed record Listening
{
    public static readonly Listening None = new();

    /// <summary>Since when the shell has waited for a frame; time spent not reading does not count.</summary>
    public TimeSpan? Since { get; init; }

    public bool Probed { get; init; }

    public static Listening Started(TimeSpan now) => new() { Since = now };

    public Listening PingSent() => this with { Probed = true };
}
