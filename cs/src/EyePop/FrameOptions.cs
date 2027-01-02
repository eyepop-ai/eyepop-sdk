namespace EyePop;

/// <summary>What to cut and shrink a frame of a recording to.</summary>
public sealed record FrameOptions
{
    /// <summary>Cuts the frame, such as to a predicted object with <see cref="FrameBox.Around"/>.</summary>
    public FrameBox? Box { get; init; }

    /// <summary>Shrinks the frame to at most this width, keeping its aspect ratio.</summary>
    public int? MaxWidth { get; init; }

    /// <summary>Shrinks the frame to at most this height, keeping its aspect ratio.</summary>
    public int? MaxHeight { get; init; }
}

/// <summary>A part of a frame, in pixels from its top left. It is widened to whole pixels.</summary>
/// <param name="X">The left edge.</param>
/// <param name="Y">The top edge.</param>
/// <param name="Width">The width.</param>
/// <param name="Height">The height.</param>
public sealed record FrameBox(double X, double Y, double Width, double Height)
{
    /// <summary>The box of a predicted object.</summary>
    /// <param name="predicted">An object of a prediction, such as a person.</param>
    /// <exception cref="EyePopException">The object has no box.</exception>
    public static FrameBox Around(PredictedObject predicted) =>
        predicted is { X: { } x, Y: { } y, Width: { } width, Height: { } height }
            ? new FrameBox(x, y, width, height)
            : throw new EyePopException(ErrorCode.InvalidRequest, "The object has no box.");
}
