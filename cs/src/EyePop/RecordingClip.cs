namespace EyePop;

/// <summary>A part of a recording as an MP4 that streams. Dispose it when the video is read.</summary>
public sealed class RecordingClip : IDisposable
{
    /// <summary>The MP4, read once from start to end while it arrives.</summary>
    public required Stream Video { get; init; }

    /// <summary>The timestamp of the clip's first frame, in nanoseconds.</summary>
    public required long Start { get; init; }

    /// <summary>The timestamp of the clip's last frame, in nanoseconds.</summary>
    public required long End { get; init; }

    /// <summary>What the clip cost.</summary>
    public double ComputeUnits { get; init; }

    /// <summary>Closes <see cref="Video"/>.</summary>
    public void Dispose() => Video.Dispose();
}
