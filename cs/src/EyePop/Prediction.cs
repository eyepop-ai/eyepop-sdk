using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace EyePop;

/// <summary>What the Pop found in one frame. Coordinates are source pixels from the top left.</summary>
public sealed record Prediction
{
    /// <summary>Nanoseconds from the start of the media.</summary>
    [JsonPropertyName("timestamp")] public long? Timestamp { get; init; }
    /// <summary>The timestamp in seconds.</summary>
    [JsonPropertyName("seconds")] public double? Seconds { get; init; }
    /// <summary>A media-specific offset. For video, the frame number.</summary>
    [JsonPropertyName("offset")] public long? Offset { get; init; }
    /// <summary>The length of media this prediction covers.</summary>
    [JsonPropertyName("duration")] public long? Duration { get; init; }
    /// <summary>When the media was captured, if the source says.</summary>
    [JsonPropertyName("captured_at")] public long? CapturedAt { get; init; }
    /// <summary>Identifies the source media.</summary>
    [JsonPropertyName("source_id")] public string? SourceId { get; init; }
    /// <summary>Width of the source frame.</summary>
    [JsonPropertyName("source_width")] public long? SourceWidth { get; init; }
    /// <summary>Height of the source frame.</summary>
    [JsonPropertyName("source_height")] public long? SourceHeight { get; init; }
    /// <summary>Compute units the frame used.</summary>
    [JsonPropertyName("compute_units")] public double? ComputeUnits { get; init; }
    /// <summary>The same in milli compute units.</summary>
    [JsonPropertyName("milli_compute_units")] public long? MilliComputeUnits { get; init; }
    /// <summary>True on a selected prediction, which describes an earlier frame.</summary>
    [JsonPropertyName("selected")] public bool? Selected { get; init; }
    /// <summary>The objects found. Empty when nothing was found.</summary>
    [JsonPropertyName("objects")] public IReadOnlyList<PredictedObject> Objects { get; init; } = [];
    /// <summary>Labels for the whole frame.</summary>
    [JsonPropertyName("classes")] public IReadOnlyList<PredictedClass>? Classes { get; init; }
    /// <summary>Text found in the frame.</summary>
    [JsonPropertyName("texts")] public IReadOnlyList<PredictedText>? Texts { get; init; }
    /// <summary>Groups of key points.</summary>
    [JsonPropertyName("keyPoints")] public IReadOnlyList<PredictedKeyPoints>? KeyPoints { get; init; }
    /// <summary>3D meshes found in the frame.</summary>
    [JsonPropertyName("meshes")] public IReadOnlyList<PredictedMesh>? Meshes { get; init; }
    /// <summary>The depth map.</summary>
    [JsonPropertyName("depth")] public Depth? Depth { get; init; }
    /// <summary>Model token sequences.</summary>
    [JsonPropertyName("tokens")] public IReadOnlyList<PredictedTokens>? Tokens { get; init; }
    /// <summary>Further results of the abilities, as raw JSON.</summary>
    [JsonPropertyName("details")] public IReadOnlyList<JsonObject>? Details { get; init; }
    /// <summary>Tracks that started or ended at this frame.</summary>
    [JsonPropertyName("track_events")] public IReadOnlyList<TrackEvent>? TrackEvents { get; init; }
    /// <summary>Members this version does not know, such as raw output, features and embeddings, as the server sent them.</summary>
    [JsonExtensionData] public JsonObject? AdditionalProperties { get; init; }
}

/// <summary>An object found in a frame, with its bounding box.</summary>
public sealed record PredictedObject
{
    /// <summary>The object's class.</summary>
    [JsonPropertyName("classLabel")] public string? ClassLabel { get; init; }
    /// <summary>The model's confidence.</summary>
    [JsonPropertyName("confidence")] public double? Confidence { get; init; }
    /// <summary>The category of the result.</summary>
    [JsonPropertyName("category")] public string? Category { get; init; }
    /// <summary>Left edge of the box.</summary>
    [JsonPropertyName("x")] public double? X { get; init; }
    /// <summary>Top edge of the box.</summary>
    [JsonPropertyName("y")] public double? Y { get; init; }
    /// <summary>Width of the box.</summary>
    [JsonPropertyName("width")] public double? Width { get; init; }
    /// <summary>Height of the box.</summary>
    [JsonPropertyName("height")] public double? Height { get; init; }
    /// <summary>The object's orientation.</summary>
    [JsonPropertyName("orientation")] public double? Orientation { get; init; }
    /// <summary>The object's track, the same across frames.</summary>
    [JsonPropertyName("trackId")] public long? TrackId { get; init; }
    /// <summary>The object's global id.</summary>
    [JsonPropertyName("globalObjectId")] public long? GlobalObjectId { get; init; }
    /// <summary>The object's outline.</summary>
    [JsonPropertyName("outline")] public IReadOnlyList<Point>? Outline { get; init; }
    /// <summary>The object's contours.</summary>
    [JsonPropertyName("contours")] public IReadOnlyList<Contour>? Contours { get; init; }
    /// <summary>The segmentation mask.</summary>
    [JsonPropertyName("mask")] public Mask? Mask { get; init; }
    /// <summary>Objects found inside this one.</summary>
    [JsonPropertyName("objects")] public IReadOnlyList<PredictedObject>? Objects { get; init; }
    /// <summary>Further labels.</summary>
    [JsonPropertyName("classes")] public IReadOnlyList<PredictedClass>? Classes { get; init; }
    /// <summary>Text found in the object.</summary>
    [JsonPropertyName("texts")] public IReadOnlyList<PredictedText>? Texts { get; init; }
    /// <summary>Groups of key points.</summary>
    [JsonPropertyName("keyPoints")] public IReadOnlyList<PredictedKeyPoints>? KeyPoints { get; init; }
    /// <summary>3D meshes of the object.</summary>
    [JsonPropertyName("meshes")] public IReadOnlyList<PredictedMesh>? Meshes { get; init; }
    /// <summary>Further results of the abilities, as raw JSON.</summary>
    [JsonPropertyName("details")] public IReadOnlyList<JsonObject>? Details { get; init; }
    /// <summary>Members this version does not know, as the server sent them.</summary>
    [JsonExtensionData] public JsonObject? AdditionalProperties { get; init; }
}

/// <summary>A point. World coordinates are in metres.</summary>
public record Point
{
    /// <summary>Distance from the left edge.</summary>
    [JsonPropertyName("x")] public double? X { get; init; }
    /// <summary>Distance from the top edge.</summary>
    [JsonPropertyName("y")] public double? Y { get; init; }
    /// <summary>Model-relative depth.</summary>
    [JsonPropertyName("z")] public double? Z { get; init; }
    /// <summary>X in the world.</summary>
    [JsonPropertyName("worldX")] public double? WorldX { get; init; }
    /// <summary>Y in the world.</summary>
    [JsonPropertyName("worldY")] public double? WorldY { get; init; }
    /// <summary>Z in the world.</summary>
    [JsonPropertyName("worldZ")] public double? WorldZ { get; init; }
}

/// <summary>A named point, such as a joint.</summary>
public sealed record PredictedKeyPoint : Point
{
    /// <summary>The key point's name.</summary>
    [JsonPropertyName("classLabel")] public string? ClassLabel { get; init; }
    /// <summary>The model's confidence.</summary>
    [JsonPropertyName("confidence")] public double? Confidence { get; init; }
    /// <summary>The category of the key point.</summary>
    [JsonPropertyName("category")] public string? Category { get; init; }
    /// <summary>Whether the key point is visible.</summary>
    [JsonPropertyName("visible")] public bool? Visible { get; init; }
}

/// <summary>A closed outline with optional holes.</summary>
public sealed record Contour
{
    /// <summary>The outer ring.</summary>
    [JsonPropertyName("points")] public IReadOnlyList<Point>? Points { get; init; }
    /// <summary>Inner rings cut out of the contour.</summary>
    [JsonPropertyName("cutouts")] public IReadOnlyList<IReadOnlyList<Point>>? Cutouts { get; init; }
}

/// <summary>A segmentation mask.</summary>
public sealed record Mask
{
    /// <summary>Width of the bitmap.</summary>
    [JsonPropertyName("width")] public long? Width { get; init; }
    /// <summary>Height of the bitmap.</summary>
    [JsonPropertyName("height")] public long? Height { get; init; }
    /// <summary>Bytes per row.</summary>
    [JsonPropertyName("stride")] public long? Stride { get; init; }
    /// <summary>The bitmap, as base64.</summary>
    [JsonPropertyName("bitmap")] public string? Bitmap { get; init; }
    /// <summary>World coordinates of the mask pixels, as base64.</summary>
    [JsonPropertyName("world")] public string? World { get; init; }
}

/// <summary>A label with a confidence.</summary>
public sealed record PredictedClass
{
    /// <summary>The label.</summary>
    [JsonPropertyName("classLabel")] public string? ClassLabel { get; init; }
    /// <summary>The model's confidence.</summary>
    [JsonPropertyName("confidence")] public double? Confidence { get; init; }
    /// <summary>The category of the label.</summary>
    [JsonPropertyName("category")] public string? Category { get; init; }
}

/// <summary>Text read from a frame or an object.</summary>
public sealed record PredictedText
{
    /// <summary>The text.</summary>
    [JsonPropertyName("text")] public string? Text { get; init; }
    /// <summary>The model's confidence.</summary>
    [JsonPropertyName("confidence")] public double? Confidence { get; init; }
    /// <summary>The category of the text.</summary>
    [JsonPropertyName("category")] public string? Category { get; init; }
}

/// <summary>A group of key points, such as the joints of one body.</summary>
public sealed record PredictedKeyPoints
{
    /// <summary>The model's confidence.</summary>
    [JsonPropertyName("confidence")] public double? Confidence { get; init; }
    /// <summary>The category of the group.</summary>
    [JsonPropertyName("category")] public string? Category { get; init; }
    /// <summary>The key points.</summary>
    [JsonPropertyName("points")] public IReadOnlyList<PredictedKeyPoint>? Points { get; init; }
}

/// <summary>A mesh of points.</summary>
public sealed record PredictedMesh
{
    /// <summary>The model's confidence.</summary>
    [JsonPropertyName("confidence")] public double? Confidence { get; init; }
    /// <summary>The category of the mesh.</summary>
    [JsonPropertyName("category")] public string? Category { get; init; }
    /// <summary>The mesh's points.</summary>
    [JsonPropertyName("points")] public IReadOnlyList<Point>? Points { get; init; }
}

/// <summary>A frame's depth map.</summary>
public sealed record Depth
{
    /// <summary>Width of the map.</summary>
    [JsonPropertyName("width")] public long? Width { get; init; }
    /// <summary>Height of the map.</summary>
    [JsonPropertyName("height")] public long? Height { get; init; }
    /// <summary>What the values mean.</summary>
    [JsonPropertyName("semantic")] public string? Semantic { get; init; }
    /// <summary>The map's values, as base64.</summary>
    [JsonPropertyName("values")] public string? Values { get; init; }
    /// <summary>World coordinates of the map's pixels, as base64.</summary>
    [JsonPropertyName("world")] public string? World { get; init; }
}

/// <summary>A sequence of model tokens, not decoded.</summary>
public sealed record PredictedTokens
{
    /// <summary>The model's confidence.</summary>
    [JsonPropertyName("confidence")] public double? Confidence { get; init; }
    /// <summary>The category of the tokens.</summary>
    [JsonPropertyName("category")] public string? Category { get; init; }
    /// <summary>The token ids.</summary>
    [JsonPropertyName("tokens")] public IReadOnlyList<long>? Tokens { get; init; }
}

/// <summary>A track that started or ended.</summary>
public sealed record TrackEvent
{
    /// <summary>The track's id.</summary>
    [JsonPropertyName("track_id")] public long? TrackId { get; init; }
    /// <summary>True when the track ended.</summary>
    [JsonPropertyName("is_ended")] public bool? IsEnded { get; init; }
    /// <summary>Start, in nanoseconds.</summary>
    [JsonPropertyName("started_at")] public long? StartedAt { get; init; }
    /// <summary>End, in nanoseconds.</summary>
    [JsonPropertyName("ended_at")] public long? EndedAt { get; init; }
}
