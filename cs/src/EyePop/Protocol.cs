using System.Diagnostics.CodeAnalysis;

namespace EyePop.Protocol;

public partial record Pop
{
    /// <summary>A Pop that runs one ability, named with its version, such as <c>eyepop.person:latest</c>. An ability named without a version gets <c>:latest</c>.</summary>
    public static implicit operator Pop(string ability) => new()
    {
        Components = [new InferenceComponent { Ability = ability.Contains(':') ? ability : $"{ability}:latest" }],
    };
}

// The generated variants of a union require their `type`. These constructors set it, so an app never writes it.

public partial record InferenceComponent
{
    /// <summary>Sets <c>type</c> for you.</summary>
    [SetsRequiredMembers]
    public InferenceComponent() => Type = InferenceComponentType.Inference;
}

public partial record TrackingComponent
{
    /// <summary>Sets <c>type</c> for you.</summary>
    [SetsRequiredMembers]
    public TrackingComponent() => Type = TrackingComponentType.Tracking;
}

public partial record ForwardComponent
{
    /// <summary>Sets <c>type</c> for you.</summary>
    [SetsRequiredMembers]
    public ForwardComponent() => Type = ForwardComponentType.Forward;
}

public partial record ContourFinderComponent
{
    /// <summary>Sets <c>type</c> for you.</summary>
    [SetsRequiredMembers]
    public ContourFinderComponent() => Type = ContourFinderComponentType.ContourFinder;
}

public partial record ComponentFinderComponent
{
    /// <summary>Sets <c>type</c> for you.</summary>
    [SetsRequiredMembers]
    public ComponentFinderComponent() => Type = ComponentFinderComponentType.ComponentFinder;
}

public partial record RoiRectangle
{
    /// <summary>A rectangle, in source pixels from the top left of the frame.</summary>
    [SetsRequiredMembers]
    public RoiRectangle(double x, double y, double width, double height)
    {
        Type = RoiRectangleType.Rectangle;
        X = x;
        Y = y;
        Width = width;
        Height = height;
    }
}

public partial record RoiContour
{
    /// <summary>A polygon through the points, in source pixels from the top left of the frame.</summary>
    [SetsRequiredMembers]
    public RoiContour(List<RoiContourPoint> points)
    {
        Type = RoiContourType.Contour;
        Points = points;
    }
}

internal interface ICommand
{
    string Id { get; }
}

partial record SetPop : ICommand;

partial record Ping : ICommand;

partial record Uploaded : ICommand;

partial record StopSource : ICommand;

partial record Quit : ICommand;

partial record GetGraph : ICommand;

/// <summary>Starts a source.</summary>
public partial record SetSource : ICommand
{
    internal static SetSource For(string id, SourceOptions options) => new()
    {
        Type = SetSourceType.SetSource,
        Id = id,
        Params = options.Params,
        Fps = options.Fps,
        Roi = options.Roi,
        Camera = options.Camera,
        Live = options.Live,
        Mode = options.Mode,
        RealTime = options.RealTime,
        Paced = options.Paced,
        VideoMode = options.VideoMode,
        TargetResolution = options.TargetResolution,
        MotionDetect = options.MotionDetect,
        MotionSensitivity = options.MotionSensitivity,
        MotionThreshold = options.MotionThreshold,
        MotionGap = options.MotionGap,
        MotionGridX = options.MotionGridX,
        MotionGridY = options.MotionGridY,
        Outputs = options.Outputs,
        Events = options.Events,
        Dataset = options.Dataset,
        MediaCacheSeconds = options.MediaCacheSeconds,
        MediaCacheReencode = options.MediaCacheReencode,
        RecordingQuality = options.RecordingQuality,
        RecordMotionOnly = options.RecordMotionOnly,
        MotionPreRoll = options.MotionPreRoll,
        MotionPostRoll = options.MotionPostRoll,
    };
}

partial record Send : IUploadEvent;

partial record Credit : IUploadEvent;

partial record EndMessage : IUploadEvent;

public partial record Prediction
{
    internal Prediction WithObjectsListed() => Objects is null ? this with { Objects = [] } : this;
}
