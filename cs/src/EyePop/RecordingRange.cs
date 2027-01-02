namespace EyePop;

/// <summary>The part of a recording that EyePop holds, in nanoseconds.</summary>
/// <param name="Start">The first moment.</param>
/// <param name="End">The last moment.</param>
public sealed record RecordingRange(long Start, long End);
