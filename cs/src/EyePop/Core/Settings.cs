namespace EyePop.Core;

/// <summary>The supervision settings. Each default is the one docs/sdk-interface.md states.</summary>
internal sealed record Settings
{
    public TimeSpan InitialDelay { get; init; } = TimeSpan.FromSeconds(1);
    public TimeSpan CapDelay { get; init; } = TimeSpan.FromSeconds(60);
    public TimeSpan HealthyDuration { get; init; } = TimeSpan.FromSeconds(30);
    public TimeSpan GiveUpDuration { get; init; } = TimeSpan.FromMinutes(15);

    /// <summary>The most sources that may wait for room. The server's own limit on open sources, which is why it is the default.</summary>
    public int WaitingLimit { get; init; } = 256;

    /// <summary>How long the waiting list may go without its head being accepted before a finite waiting source gives up.</summary>
    public TimeSpan WaitBound { get; init; } = TimeSpan.FromMinutes(15);

    /// <summary>A token with less than this left is exchanged again before a connect.</summary>
    public TimeSpan TokenMargin { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>
    /// How long the shell may wait for a frame before the socket counts as dead. Half-way through, the step sends a ping of
    /// its own, because a client socket answers the server's pings inside the transport and a quiet healthy socket cannot
    /// be told from a dead one by waiting.
    /// </summary>
    public TimeSpan Liveness { get; init; } = TimeSpan.FromSeconds(60);
}
