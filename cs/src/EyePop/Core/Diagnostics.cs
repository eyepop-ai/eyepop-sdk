namespace EyePop.Core;

/// <summary>What <see cref="Pipeline.Status"/> reports besides the phase.</summary>
internal sealed record Diagnostics
{
    /// <summary>Every reconnect the step began: each attempt that followed a failure, failed attempts included. A terminal failure, going idle and a give-up are not one.</summary>
    public int Reconnects { get; init; }

    /// <summary>Frames the shell could not decode and skipped, and why the last one failed.</summary>
    public int Malformed { get; init; }

    public string? LastMalformed { get; init; }

    /// <summary>The latest error: the cause of a reconnect or of the end of the Pipeline (even with no source open), what a step reported to a Run or a command, or what the server sent that belongs to neither.</summary>
    public EyePopException? LastError { get; init; }

    public Diagnostics FrameSkipped(string reason) => this with { Malformed = Malformed + 1, LastMalformed = reason };

    public Diagnostics Reconnecting(EyePopException cause) => this with { Reconnects = Reconnects + 1, LastError = cause };

    public Diagnostics Failed(EyePopException error) => this with { LastError = error };
}
