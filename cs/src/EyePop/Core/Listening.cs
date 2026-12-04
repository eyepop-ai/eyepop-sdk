namespace EyePop.Core;

/// <summary>The liveness clock of the socket the shell reads from: see <see cref="Settings.Liveness"/>.</summary>
internal sealed record Listening
{
    public static readonly Listening None = new();

    /// <summary>
    /// Since when the shell has waited for a frame, set by <see cref="Input.Reading"/> and cleared by any frame. Time the
    /// shell spends not reading (no consumer pulls) is not silence, so it never counts. Null while not reading.
    /// </summary>
    public TimeSpan? Since { get; init; }

    /// <summary>The step already sent its own ping in this wait for a frame.</summary>
    public bool Probed { get; init; }

    public static Listening Started(TimeSpan now) => new() { Since = now };

    public Listening PingSent() => this with { Probed = true };
}
