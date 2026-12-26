using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace EyePop;

/// <summary>Options for one source, sent as set. An unset one takes the Pop's default, else EyePop's.</summary>
public record SourceOptions
{
    /// <summary>Parameters for inference components, for this source.</summary>
    [JsonPropertyName("params")] public IReadOnlyList<ComponentParams>? Params { get; init; }
    /// <summary>How often a video is processed: <c>1/2</c> is one frame every two seconds. Unset, every frame.</summary>
    [JsonPropertyName("fps")] public string? Fps { get; init; }
    /// <summary>The region that crops every frame before inference.</summary>
    [JsonPropertyName("roi")] public Roi? Roi { get; init; }
    /// <summary>Calibration of the camera that made the source.</summary>
    [JsonPropertyName("camera")] public Camera? Camera { get; init; }
    /// <summary>Overrides whether the source is live, as an RTSP or RTMP URL is by default. A slow client loses live predictions.</summary>
    [JsonPropertyName("live")] public bool? Live { get; init; }
    /// <summary>Whether the source waits its turn or takes over.</summary>
    [JsonPropertyName("mode")] public SourceMode? Mode { get; init; }
    /// <summary>For a live upload: the media is sent as it is captured. Changes nothing, and is not allowed with <see cref="Paced"/>.</summary>
    [JsonPropertyName("realTime")] public bool? RealTime { get; init; }
    /// <summary>For a live upload of a recorded file: plays it at its own speed.</summary>
    [JsonPropertyName("paced")] public bool? Paced { get; init; }
    /// <summary>For an upload: how the video is taken in. A video that is not live is buffered by default.</summary>
    [JsonPropertyName("videoMode")] public VideoMode? VideoMode { get; init; }
    /// <summary>Scales frames down to fit this box before inference, keeping the aspect ratio. Never scales up.</summary>
    [JsonPropertyName("targetResolution")] public TargetResolution? TargetResolution { get; init; }
    /// <summary>Runs the Pop only while something moves. A group takes no motion option.</summary>
    [JsonPropertyName("motionDetect")] public bool? MotionDetect { get; init; }
    /// <summary>How readily a grid cell counts as moved, from 0 to 1; 0.75 by default.</summary>
    [JsonPropertyName("motionSensitivity")] public double? MotionSensitivity { get; init; }
    /// <summary>The share of grid cells that must move, from 0 to 1; 0.01 by default.</summary>
    [JsonPropertyName("motionThreshold")] public double? MotionThreshold { get; init; }
    /// <summary>Seconds without movement before the motion is over, 1 to 60; 1 by default.</summary>
    [JsonPropertyName("motionGap")] public long? MotionGap { get; init; }
    /// <summary>Motion detection grid cells across the frame, 8 to 32; 10 by default.</summary>
    [JsonPropertyName("motionGridX")] public long? MotionGridX { get; init; }
    /// <summary>Motion detection grid cells down the frame, 8 to 32; 10 by default.</summary>
    [JsonPropertyName("motionGridY")] public long? MotionGridY { get; init; }
    /// <summary>Webhooks that get the source's results.</summary>
    [JsonPropertyName("outputs")] public IReadOnlyList<Output>? Outputs { get; init; }
    /// <summary>The predictions sent back, all by default. Name only one of <see cref="SourceEvent.PredictionMade"/> and <see cref="SourceEvent.PredictionTracked"/>; a photo or group must take <see cref="SourceEvent.PredictionMade"/>.</summary>
    [JsonPropertyName("events")] public IReadOnlyList<SourceEvent>? Events { get; init; }
    /// <summary>Keeps the recording and its predictions in a dataset. Records 3600 seconds unless <see cref="MediaCacheSeconds"/> is set, then at least 600.</summary>
    [JsonPropertyName("dataset")] public Dataset? Dataset { get; init; }
    /// <summary>Records the source and keeps the last this many seconds.</summary>
    [JsonPropertyName("mediaCacheSeconds")] public long? MediaCacheSeconds { get; init; }
    /// <summary>Encodes the recording again, with a keyframe every 2 seconds.</summary>
    [JsonPropertyName("mediaCacheReencode")] public bool? MediaCacheReencode { get; init; }
    /// <summary>Records only around motion. Needs <see cref="MotionDetect"/>, <see cref="MediaCacheReencode"/>, and <see cref="MediaCacheSeconds"/> or <see cref="Dataset"/>.</summary>
    [JsonPropertyName("mediaCacheMotionOnly")] public bool? MediaCacheMotionOnly { get; init; }
    /// <summary>Seconds before motion began from which frames are looked at, 0 to 60; 0.5 by default. Needs <see cref="MotionDetect"/>.</summary>
    [JsonPropertyName("motionPreRoll")] public double? MotionPreRoll { get; init; }
    /// <summary>Seconds after motion is over through which frames are looked at, 0 to 60; 0 by default. Needs <see cref="MotionDetect"/>.</summary>
    [JsonPropertyName("motionPostRoll")] public double? MotionPostRoll { get; init; }
}

/// <summary>What a source does when another is playing.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<SourceMode>))]
public enum SourceMode
{
    /// <summary>Plays after the sources set before it. The default. Refused for a live source while another is open.</summary>
    [JsonStringEnumMemberName("queue")] Queue,
    /// <summary>Drops the playing and queued sources, then plays this one.</summary>
    [JsonStringEnumMemberName("preempt")] Preempt,
}

/// <summary>How an uploaded video is taken in.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<VideoMode>))]
public enum VideoMode
{
    /// <summary>Takes in the whole video before it plays, so that it can seek in it. Not for a live upload.</summary>
    [JsonStringEnumMemberName("buffer")] Buffer,
    /// <summary>Plays the video as it arrives.</summary>
    [JsonStringEnumMemberName("stream")] Stream,
}

/// <summary>A prediction event a source sends back.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<SourceEvent>))]
public enum SourceEvent
{
    /// <summary>The prediction of every frame.</summary>
    [JsonStringEnumMemberName("prediction.made")] PredictionMade,
    /// <summary>Only the predictions that start or end a track.</summary>
    [JsonStringEnumMemberName("prediction.tracked")] PredictionTracked,
    /// <summary>The best past frame of a track, picked by a Pop's select operator. Arrives after later frames.</summary>
    [JsonStringEnumMemberName("prediction.selected")] PredictionSelected,
}

/// <summary>Parameters for one inference component.</summary>
public sealed record ComponentParams
{
    /// <summary>The id of the inference component.</summary>
    [JsonPropertyName("componentId")] public required long ComponentId { get; init; }
    /// <summary>The parameter values.</summary>
    [JsonPropertyName("values")] public required JsonObject Values { get; init; }
}

/// <summary>A region that crops every frame. Coordinates are source pixels from the top left.</summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]
[JsonDerivedType(typeof(RoiRectangle), "rectangle")]
[JsonDerivedType(typeof(RoiContour), "contour")]
public abstract record Roi;

/// <summary>A rectangular region.</summary>
public sealed record RoiRectangle : Roi
{
    /// <summary>Left edge, in source pixels.</summary>
    [JsonPropertyName("x")] public required double X { get; init; }
    /// <summary>Top edge, in source pixels.</summary>
    [JsonPropertyName("y")] public required double Y { get; init; }
    /// <summary>Width, in source pixels.</summary>
    [JsonPropertyName("width")] public required double Width { get; init; }
    /// <summary>Height, in source pixels.</summary>
    [JsonPropertyName("height")] public required double Height { get; init; }
}

/// <summary>A region bounded by a ring of points.</summary>
public sealed record RoiContour : Roi
{
    /// <summary>The ring's points, in order.</summary>
    [JsonPropertyName("points")] public required IReadOnlyList<RoiContourPoint> Points { get; init; }
}

/// <summary>A point of a contour region.</summary>
public sealed record RoiContourPoint
{
    /// <summary>Source pixels from the frame's left edge.</summary>
    [JsonPropertyName("x")] public required double X { get; init; }
    /// <summary>Source pixels from the frame's top edge.</summary>
    [JsonPropertyName("y")] public required double Y { get; init; }
}

/// <summary>Camera calibration, used to turn depth into world coordinates.</summary>
public sealed record Camera
{
    /// <summary>The lens. Set exactly one of this and <see cref="HfovDegrees"/>.</summary>
    [JsonPropertyName("intrinsics")] public CameraIntrinsics? Intrinsics { get; init; }
    /// <summary>Horizontal field of view in degrees, above 0 and below 180. A shorthand for <see cref="Intrinsics"/>.</summary>
    [JsonPropertyName("hfovDegrees")] public double? HfovDegrees { get; init; }
    /// <summary>Lens distortion. Unset is a rectilinear lens.</summary>
    [JsonPropertyName("distortion")] public CameraDistortion? Distortion { get; init; }
    /// <summary>Where the camera stands in the world. Unset, world coordinates are in the camera's own frame.</summary>
    [JsonPropertyName("extrinsics")] public CameraExtrinsics? Extrinsics { get; init; }
}

/// <summary>A pinhole lens, in fractions of the frame.</summary>
public sealed record CameraIntrinsics
{
    /// <summary>Focal length over the frame width.</summary>
    [JsonPropertyName("fx")] public required double Fx { get; init; }
    /// <summary>Focal length over the frame height.</summary>
    [JsonPropertyName("fy")] public required double Fy { get; init; }
    /// <summary>Principal point across, 0.5 when centred.</summary>
    [JsonPropertyName("cx")] public required double Cx { get; init; }
    /// <summary>Principal point down, 0.5 when centred.</summary>
    [JsonPropertyName("cy")] public required double Cy { get; init; }
}

/// <summary>OpenCV Brown-Conrady distortion coefficients.</summary>
public sealed record CameraDistortion
{
    /// <summary>First radial coefficient.</summary>
    [JsonPropertyName("k1")] public double? K1 { get; init; }
    /// <summary>Second radial coefficient.</summary>
    [JsonPropertyName("k2")] public double? K2 { get; init; }
    /// <summary>First tangential coefficient.</summary>
    [JsonPropertyName("p1")] public double? P1 { get; init; }
    /// <summary>Second tangential coefficient.</summary>
    [JsonPropertyName("p2")] public double? P2 { get; init; }
    /// <summary>Third radial coefficient.</summary>
    [JsonPropertyName("k3")] public double? K3 { get; init; }
}

/// <summary>The camera-to-world pose.</summary>
public sealed record CameraExtrinsics
{
    /// <summary>The camera's rotation.</summary>
    [JsonPropertyName("rotation")] public CameraExtrinsicsRotation? Rotation { get; init; }
    /// <summary>Where the camera sits.</summary>
    [JsonPropertyName("translation")] public CameraExtrinsicsTranslation? Translation { get; init; }
}

/// <summary>A unit quaternion.</summary>
public sealed record CameraExtrinsicsRotation
{
    /// <summary>Scalar part.</summary>
    [JsonPropertyName("w")] public required double W { get; init; }
    /// <summary>X part.</summary>
    [JsonPropertyName("x")] public required double X { get; init; }
    /// <summary>Y part.</summary>
    [JsonPropertyName("y")] public required double Y { get; init; }
    /// <summary>Z part.</summary>
    [JsonPropertyName("z")] public required double Z { get; init; }
}

/// <summary>A position in metres.</summary>
public sealed record CameraExtrinsicsTranslation
{
    /// <summary>X position.</summary>
    [JsonPropertyName("x")] public required double X { get; init; }
    /// <summary>Y position.</summary>
    [JsonPropertyName("y")] public required double Y { get; init; }
    /// <summary>Z position.</summary>
    [JsonPropertyName("z")] public required double Z { get; init; }
}

/// <summary>A box, in pixels.</summary>
public sealed record TargetResolution
{
    /// <summary>Width of the box in pixels, 64 to 16384.</summary>
    [JsonPropertyName("width")] public required long Width { get; init; }
    /// <summary>Height of the box in pixels, 64 to 16384.</summary>
    [JsonPropertyName("height")] public required long Height { get; init; }
}

/// <summary>Where a source's results go, besides to you.</summary>
public sealed record Output
{
    /// <summary>Names the output in warnings. Unique within a source.</summary>
    [JsonPropertyName("name")] public required string Name { get; init; }
    /// <summary>Always <c>webhook</c>, the only kind of output.</summary>
    [JsonPropertyName("type")] public string Type => "webhook";
    /// <summary>False turns the output off.</summary>
    [JsonPropertyName("enabled")] public bool? Enabled { get; init; }
    /// <summary>All but <see cref="OutputEvent.PredictionTracked"/> by default. Name only one of <see cref="OutputEvent.PredictionMade"/> and <see cref="OutputEvent.PredictionTracked"/>.</summary>
    [JsonPropertyName("events")] public IReadOnlyList<OutputEvent>? Events { get; init; }
    /// <summary>How much of each event is sent.</summary>
    [JsonPropertyName("format")] public OutputFormat? Format { get; init; }
    /// <summary>Events that wait for delivery before the oldest is dropped, at most 100000. 0 or unset means 1000.</summary>
    [JsonPropertyName("queue")] public long? Queue { get; init; }
    /// <summary>Where the events are sent.</summary>
    [JsonPropertyName("webhook")] public required Webhook Webhook { get; init; }
    /// <summary>Sends several events in one request.</summary>
    [JsonPropertyName("batch")] public OutputBatch? Batch { get; init; }
    /// <summary>How a failed delivery is tried again.</summary>
    [JsonPropertyName("retry")] public OutputRetry? Retry { get; init; }
}

/// <summary>An event an output takes.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<OutputEvent>))]
public enum OutputEvent
{
    /// <summary>The prediction of every frame.</summary>
    [JsonStringEnumMemberName("prediction.made")] PredictionMade,
    /// <summary>Only the predictions that start or end a track.</summary>
    [JsonStringEnumMemberName("prediction.tracked")] PredictionTracked,
    /// <summary>The best past frame of a track, picked by a Pop's select operator. Arrives after later frames.</summary>
    [JsonStringEnumMemberName("prediction.selected")] PredictionSelected,
    /// <summary>The source's start and end.</summary>
    [JsonStringEnumMemberName("stream.status_changed")] StreamStatusChanged,
}

/// <summary>How much of an event is sent.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<OutputFormat>))]
public enum OutputFormat
{
    /// <summary>The envelope with its content. The default.</summary>
    [JsonStringEnumMemberName("full")] Full,
    /// <summary>The envelope without its content.</summary>
    [JsonStringEnumMemberName("envelopeOnly")] EnvelopeOnly,
    /// <summary>Only the prediction. Other events are not sent.</summary>
    [JsonStringEnumMemberName("contentOnly")] ContentOnly,
}

/// <summary>An address that events are sent to.</summary>
public sealed record Webhook
{
    /// <summary>An <c>http</c> or <c>https</c> address.</summary>
    [JsonPropertyName("url")] public required string Url { get; init; }
    /// <summary>How long one request may take, such as <c>10s</c>.</summary>
    [JsonPropertyName("timeout")] public string? Timeout { get; init; }
    /// <summary>Headers sent with each request.</summary>
    [JsonPropertyName("headers")] public IReadOnlyDictionary<string, string>? Headers { get; init; }
}

/// <summary>How events are batched.</summary>
public sealed record OutputBatch
{
    /// <summary>The most events in one request, 1 to 1000.</summary>
    [JsonPropertyName("maxEvents")] public required long MaxEvents { get; init; }
    /// <summary>The longest an event waits for its batch, such as <c>5s</c>; 1 second by default, 1 minute at most.</summary>
    [JsonPropertyName("maxDelay")] public string? MaxDelay { get; init; }
}

/// <summary>The waits between delivery tries.</summary>
public sealed record OutputRetry
{
    /// <summary>The first wait, <c>1s</c> by default.</summary>
    [JsonPropertyName("initialBackoff")] public string? InitialBackoff { get; init; }
    /// <summary>The longest wait between tries, 60 seconds by default, not less than <see cref="InitialBackoff"/>.</summary>
    [JsonPropertyName("maxBackoff")] public string? MaxBackoff { get; init; }
    /// <summary>How long after the first try an event is dropped, 10 minutes by default, 1 hour at most.</summary>
    [JsonPropertyName("giveUpAfter")] public string? GiveUpAfter { get; init; }
}

/// <summary>A dataset that keeps the recording and its predictions.</summary>
public sealed record Dataset
{
    /// <summary>The dataset's UUID.</summary>
    [JsonPropertyName("uuid")] public required string Uuid { get; init; }
    /// <summary>Attaches the predictions to the recording as its annotation. True by default.</summary>
    [JsonPropertyName("annotate")] public bool? Annotate { get; init; }
    /// <summary>Labels the annotation <c>pop:&lt;popName></c>. Up to 128 bytes of letters, digits, <c>._+-</c>, starting with a letter or digit.</summary>
    [JsonPropertyName("popName")] public string? PopName { get; init; }
    /// <summary>Your own stable id for the camera or stream. At most 255 characters, no control characters.</summary>
    [JsonPropertyName("streamId")] public string? StreamId { get; init; }
    /// <summary>The stream's name. At most 255 characters, no control characters, only with <see cref="StreamId"/>.</summary>
    [JsonPropertyName("streamName")] public string? StreamName { get; init; }
}
