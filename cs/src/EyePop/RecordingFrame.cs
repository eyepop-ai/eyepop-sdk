namespace EyePop;

/// <summary>One frame of a recording.</summary>
public sealed record RecordingFrame
{
    /// <summary>The frame as a JPEG.</summary>
    public required byte[] Image { get; init; }

    /// <summary>What the frame cost.</summary>
    public double ComputeUnits { get; init; }
}
