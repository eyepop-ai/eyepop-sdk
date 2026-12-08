namespace EyePop.Core;

internal sealed record Diagnostics
{
    public int Reconnects { get; init; }

    public int Malformed { get; init; }

    public string? LastMalformed { get; init; }

    public EyePopException? LastError { get; init; }

    public Diagnostics FrameSkipped(string reason) => this with { Malformed = Malformed + 1, LastMalformed = reason };

    public Diagnostics Reconnecting(EyePopException cause) => this with { Reconnects = Reconnects + 1, LastError = cause };

    public Diagnostics Failed(EyePopException error) => this with { LastError = error };
}
