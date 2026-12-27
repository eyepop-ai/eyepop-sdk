using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace EyePop;

/// <summary>What the pipeline runs: its components, and settings for the whole pipeline.</summary>
public sealed record Pop
{
    /// <summary>The first components to run. Each names the next ones in its <see cref="PopComponent.Forward"/>.</summary>
    [JsonPropertyName("components")] public required IReadOnlyList<PopComponent> Components { get; init; }
    /// <summary>A JSONata expression applied to the result.</summary>
    [JsonPropertyName("postTransform")] public string? PostTransform { get; init; }
    /// <summary>Options every source takes unless it sets its own.</summary>
    [JsonPropertyName("defaults")] public SourceDefaults? Defaults { get; init; }
    /// <summary>The depth ability that feeds world coordinates.</summary>
    [JsonPropertyName("depthMap")] public PopDepthMap? DepthMap { get; init; }

    /// <summary>A Pop that runs one ability, named with its version, such as <c>eyepop.person:latest</c>. An ability named without a version gets <c>:latest</c>.</summary>
    public static implicit operator Pop(string ability) => new()
    {
        Components = [new InferenceComponent { Ability = ability.Contains(':') ? ability : $"{ability}:latest" }],
    };
}

/// <summary>One step of a Pop.</summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]
[JsonDerivedType(typeof(InferenceComponent), "inference")]
[JsonDerivedType(typeof(TrackingComponent), "tracking")]
[JsonDerivedType(typeof(ForwardComponent), "forward")]
[JsonDerivedType(typeof(ContourFinderComponent), "contour_finder")]
[JsonDerivedType(typeof(ComponentFinderComponent), "component_finder")]
public abstract record PopComponent
{
    /// <summary>Unique within the Pop; <see cref="ComponentParams"/> names it. The pipeline numbers the components that leave it out.</summary>
    [JsonPropertyName("id")] public long? Id { get; init; }
    /// <summary>What happens next with what the component found.</summary>
    [JsonPropertyName("forward")] public PopForward? Forward { get; init; }
}

/// <summary>Runs an ability. Set exactly one of <see cref="Ability"/> and <see cref="AbilityUuid"/>.</summary>
public sealed record InferenceComponent : PopComponent
{
    /// <summary>The ability's name and version, such as <c>eyepop.person:latest</c>.</summary>
    [JsonPropertyName("ability")] public string? Ability { get; init; }
    /// <summary>The ability's UUID.</summary>
    [JsonPropertyName("abilityUuid")] public string? AbilityUuid { get; init; }
    /// <summary>Parameters for the ability, such as <c>prompts</c>.</summary>
    [JsonPropertyName("params")] public JsonObject? Params { get; init; }
    /// <summary>Points also carry world coordinates. Needs <see cref="Pop.DepthMap"/>.</summary>
    [JsonPropertyName("toWorld")] public bool? ToWorld { get; init; }
    /// <summary>Leaves the predictions out of the result.</summary>
    [JsonPropertyName("hidden")] public bool? Hidden { get; init; }
    /// <summary>A name put on every prediction of this component.</summary>
    [JsonPropertyName("categoryName")] public string? CategoryName { get; init; }
    /// <summary>Drops predictions below this confidence, from 0 to 1.</summary>
    [JsonPropertyName("confidenceThreshold")] public double? ConfidenceThreshold { get; init; }
    /// <summary>Drops objects smaller than this fraction of the frame.</summary>
    [JsonPropertyName("objectAreaThreshold")] public double? ObjectAreaThreshold { get; init; }
    /// <summary>Keeps only this many predictions, the most confident ones.</summary>
    [JsonPropertyName("topK")] public long? TopK { get; init; }
    /// <summary>Keeps only this many classes per prediction.</summary>
    [JsonPropertyName("topKClasses")] public long? TopKClasses { get; init; }
    /// <summary>One object can have several class labels.</summary>
    [JsonPropertyName("multiClass")] public bool? MultiClass { get; init; }
    /// <summary>Keeps only these class labels.</summary>
    [JsonPropertyName("classes")] public IReadOnlyList<string>? Classes { get; init; }
    /// <summary>What to run the ability for. Usually unset, and the ability decides.</summary>
    [JsonPropertyName("inferenceTypes")] public IReadOnlyList<InferenceType>? InferenceTypes { get; init; }
    /// <summary>Video frames a second to look at, as a fraction such as <c>3/2</c>.</summary>
    [JsonPropertyName("targetFps")] public string? TargetFps { get; init; }
    /// <summary>The length of each chunk of video.</summary>
    [JsonPropertyName("videoChunkLengthSeconds")] public double? VideoChunkLengthSeconds { get; init; }
    /// <summary>The share of a chunk the next one repeats, below 0.5 and billed again. Negative leaves a gap.</summary>
    [JsonPropertyName("videoChunkOverlap")] public double? VideoChunkOverlap { get; init; }
}

/// <summary>What to run an ability for.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<InferenceType>))]
public enum InferenceType
{
    /// <summary>Labels the whole image.</summary>
    [JsonStringEnumMemberName("image_classification")] ImageClassification,
    /// <summary>Finds objects and their boxes.</summary>
    [JsonStringEnumMemberName("object_detection")] ObjectDetection,
    /// <summary>Finds key points, such as the joints of a body.</summary>
    [JsonStringEnumMemberName("key_points")] KeyPoints,
    /// <summary>Reads text.</summary>
    [JsonStringEnumMemberName("ocr")] Ocr,
    /// <summary>Finds a mesh of points, such as of a face.</summary>
    [JsonStringEnumMemberName("mesh")] Mesh,
    /// <summary>Describes an image or object as a vector of numbers.</summary>
    [JsonStringEnumMemberName("feature_vector")] FeatureVector,
    /// <summary>Labels each pixel with a class.</summary>
    [JsonStringEnumMemberName("semantic_segmentation")] SemanticSegmentation,
    /// <summary>Masks each object.</summary>
    [JsonStringEnumMemberName("segmentation")] Segmentation,
    /// <summary>The ability's undecoded output tensors.</summary>
    [JsonStringEnumMemberName("raw")] Raw,
}

/// <summary>Gives each object a track id that stays the same from frame to frame.</summary>
public sealed record TrackingComponent : PopComponent
{
    /// <summary>Points also carry world coordinates. Needs <see cref="Pop.DepthMap"/>.</summary>
    [JsonPropertyName("toWorld")] public bool? ToWorld { get; init; }
    /// <summary>Each tracker refuses the other's settings. Unset, the settings decide.</summary>
    [JsonPropertyName("tracker")] public Tracker? Tracker { get; init; }
    /// <summary>BoT-SORT: all settings for one kind of scene. A setting you set yourself wins.</summary>
    [JsonPropertyName("trackerMode")] public TrackerMode? TrackerMode { get; init; }
    /// <summary>The ability that recognises an object by its looks, by name. Set at most one of this and <see cref="ReidModelUuid"/>.</summary>
    [JsonPropertyName("reidModel")] public string? ReidModel { get; init; }
    /// <summary>The same ability, by UUID.</summary>
    [JsonPropertyName("reidModelUuid")] public string? ReidModelUuid { get; init; }
    /// <summary>How long a track is kept after its object was last seen.</summary>
    [JsonPropertyName("maxAgeSeconds")] public double? MaxAgeSeconds { get; init; }
    /// <summary>A track can change class.</summary>
    [JsonPropertyName("agnostic")] public bool? Agnostic { get; init; }
    /// <summary>DeepSORT: how long a track keeps moving after its object was last seen.</summary>
    [JsonPropertyName("predictionHorizonSeconds")] public double? PredictionHorizonSeconds { get; init; }
    /// <summary>DeepSORT: the smallest overlap that joins an object to a track.</summary>
    [JsonPropertyName("iouThreshold")] public double? IouThreshold { get; init; }
    /// <summary>DeepSORT: the smallest likeness that joins an object to a track.</summary>
    [JsonPropertyName("simThreshold")] public double? SimThreshold { get; init; }
    /// <summary>DeepSORT: how the objects move.</summary>
    [JsonPropertyName("motionModel")] public MotionModel? MotionModel { get; init; }
    /// <summary>DeepSORT: an uncertain object moves its track less.</summary>
    [JsonPropertyName("downweightLowConfidenceDetections")] public bool? DownweightLowConfidenceDetections { get; init; }
    /// <summary>DeepSORT: process noise of the box's centre.</summary>
    [JsonPropertyName("processNoisePosition")] public double? ProcessNoisePosition { get; init; }
    /// <summary>DeepSORT: process noise of the velocity.</summary>
    [JsonPropertyName("processNoiseVelocity")] public double? ProcessNoiseVelocity { get; init; }
    /// <summary>DeepSORT: process noise of the acceleration.</summary>
    [JsonPropertyName("processNoiseAcceleration")] public double? ProcessNoiseAcceleration { get; init; }
    /// <summary>DeepSORT: process noise of the box's area.</summary>
    [JsonPropertyName("processNoiseScale")] public double? ProcessNoiseScale { get; init; }
    /// <summary>DeepSORT: process noise of the box's aspect ratio.</summary>
    [JsonPropertyName("processNoiseAspectRatio")] public double? ProcessNoiseAspectRatio { get; init; }
    /// <summary>DeepSORT: measurement noise of the box's centre, across.</summary>
    [JsonPropertyName("measurementNoiseCx")] public double? MeasurementNoiseCx { get; init; }
    /// <summary>DeepSORT: measurement noise of the box's centre, down.</summary>
    [JsonPropertyName("measurementNoiseCy")] public double? MeasurementNoiseCy { get; init; }
    /// <summary>DeepSORT: measurement noise of the box's area.</summary>
    [JsonPropertyName("measurementNoiseArea")] public double? MeasurementNoiseArea { get; init; }
    /// <summary>DeepSORT: measurement noise of the box's aspect ratio.</summary>
    [JsonPropertyName("measurementNoiseAspectRatio")] public double? MeasurementNoiseAspectRatio { get; init; }
    /// <summary>DeepSORT: the weight of a new class confidence, from 0 to 1.</summary>
    [JsonPropertyName("classBeta")] public double? ClassBeta { get; init; }
    /// <summary>DeepSORT: decay of class confidence on a frame without the object, from 0 to 1.</summary>
    [JsonPropertyName("classGamma")] public double? ClassGamma { get; init; }
    /// <summary>DeepSORT: a track holds on to its class.</summary>
    [JsonPropertyName("classHysteresis")] public bool? ClassHysteresis { get; init; }
    /// <summary>DeepSORT: the confidence at which a track takes a class.</summary>
    [JsonPropertyName("classHysteresisHighThreshold")] public double? ClassHysteresisHighThreshold { get; init; }
    /// <summary>DeepSORT: the confidence below which a track lets go of its class.</summary>
    [JsonPropertyName("classHysteresisLowThreshold")] public double? ClassHysteresisLowThreshold { get; init; }
    /// <summary>DeepSORT: the fewest frames a track keeps its class.</summary>
    [JsonPropertyName("classHysteresisMinHoldFrames")] public long? ClassHysteresisMinHoldFrames { get; init; }
    /// <summary>DeepSORT: the classes a track can hold on to.</summary>
    [JsonPropertyName("classHysteresisAllowedClasses")] public IReadOnlyList<string>? ClassHysteresisAllowedClasses { get; init; }
    /// <summary>BoT-SORT: objects above this confidence are matched first.</summary>
    [JsonPropertyName("trackHighThreshold")] public double? TrackHighThreshold { get; init; }
    /// <summary>BoT-SORT: objects at or below this confidence are ignored.</summary>
    [JsonPropertyName("trackLowThreshold")] public double? TrackLowThreshold { get; init; }
    /// <summary>BoT-SORT: the confidence an object needs to start a track.</summary>
    [JsonPropertyName("newTrackThreshold")] public double? NewTrackThreshold { get; init; }
    /// <summary>BoT-SORT: the loosest match for a confident object, as 1 minus the overlap.</summary>
    [JsonPropertyName("matchThreshold")] public double? MatchThreshold { get; init; }
    /// <summary>BoT-SORT: the loosest match for an uncertain object, as 1 minus the overlap.</summary>
    [JsonPropertyName("secondMatchThreshold")] public double? SecondMatchThreshold { get; init; }
    /// <summary>BoT-SORT: the loosest match that confirms a track seen on one frame.</summary>
    [JsonPropertyName("unconfirmedMatchThreshold")] public double? UnconfirmedMatchThreshold { get; init; }
    /// <summary>BoT-SORT: confidence counts in the first match.</summary>
    [JsonPropertyName("fuseFirstAssociate")] public bool? FuseFirstAssociate { get; init; }
    /// <summary>BoT-SORT: looks count in a match. Needs <see cref="ReidModel"/> or <see cref="ReidModelUuid"/>.</summary>
    [JsonPropertyName("useEmbeddings")] public bool? UseEmbeddings { get; init; }
    /// <summary>BoT-SORT: looks count only for a pair whose 1 minus the overlap is at most this.</summary>
    [JsonPropertyName("proximityThreshold")] public double? ProximityThreshold { get; init; }
    /// <summary>BoT-SORT: looks count only for a pair that differs by at most this.</summary>
    [JsonPropertyName("appearanceThreshold")] public double? AppearanceThreshold { get; init; }
    /// <summary>BoT-SORT: how much looks count when a track is confirmed, above 0.</summary>
    [JsonPropertyName("unconfirmedEmbeddingScale")] public double? UnconfirmedEmbeddingScale { get; init; }
    /// <summary>BoT-SORT: an object has a track id from the first frame, not the second.</summary>
    [JsonPropertyName("outputUnconfirmed")] public bool? OutputUnconfirmed { get; init; }
}

/// <summary>A tracking algorithm.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<Tracker>))]
public enum Tracker
{
    /// <summary>DeepSORT. Refuses the BoT-SORT settings.</summary>
    [JsonStringEnumMemberName("deepsort")] DeepSort,
    /// <summary>BoT-SORT. Refuses the DeepSORT settings.</summary>
    [JsonStringEnumMemberName("botsort")] BotSort,
}

/// <summary>A kind of scene.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<TrackerMode>))]
public enum TrackerMode
{
    /// <summary>Many or small objects, such as crowds or traffic seen from afar.</summary>
    [JsonStringEnumMemberName("small_or_crowded")] SmallOrCrowded,
    /// <summary>A few large objects, such as vehicles close to the camera.</summary>
    [JsonStringEnumMemberName("large_and_sparse")] LargeAndSparse,
}

/// <summary>How tracked objects move.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<MotionModel>))]
public enum MotionModel
{
    /// <summary>Position only, without velocity.</summary>
    [JsonStringEnumMemberName("random_walk")] RandomWalk,
    /// <summary>Position and velocity.</summary>
    [JsonStringEnumMemberName("constant_velocity")] ConstantVelocity,
    /// <summary>Position, velocity and acceleration.</summary>
    [JsonStringEnumMemberName("constant_acceleration")] ConstantAcceleration,
}

/// <summary>Only passes frames and predictions on, to branch a Pop.</summary>
public sealed record ForwardComponent : PopComponent;

/// <summary>Turns segmentation masks into contours.</summary>
public sealed record ContourFinderComponent : PopComponent
{
    /// <summary>The shape to fit, <see cref="EyePop.ContourType.Polygon"/> by default.</summary>
    [JsonPropertyName("contourType")] public ContourType? ContourType { get; init; }
    /// <summary>Drops contours smaller than this fraction of the source. Only <see cref="EyePop.ContourType.Polygon"/> and <see cref="EyePop.ContourType.AllPixels"/> use it.</summary>
    [JsonPropertyName("areaThreshold")] public double? AreaThreshold { get; init; }
}

/// <summary>The shape fitted to a mask.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ContourType>))]
public enum ContourType
{
    /// <summary>The mask's outlines and holes, with every edge pixel.</summary>
    [JsonStringEnumMemberName("all_pixels")] AllPixels,
    /// <summary>The mask's outlines and holes, simplified to polygons.</summary>
    [JsonStringEnumMemberName("polygon")] Polygon,
    /// <summary>The convex hull of the mask.</summary>
    [JsonStringEnumMemberName("convex_hull")] ConvexHull,
    /// <summary>Circles that a Hough transform finds in the mask.</summary>
    [JsonStringEnumMemberName("hough_circles")] HoughCircles,
    /// <summary>The smallest circle around the mask.</summary>
    [JsonStringEnumMemberName("circle")] Circle,
    /// <summary>The smallest triangle around the mask.</summary>
    [JsonStringEnumMemberName("triangle")] Triangle,
    /// <summary>The smallest rectangle around the mask, at any angle.</summary>
    [JsonStringEnumMemberName("rectangle")] Rectangle,
}

/// <summary>Splits segmentation masks into the separate objects in them.</summary>
public sealed record ComponentFinderComponent : PopComponent
{
    /// <summary>The class label for each object found, by default that of the object it came from.</summary>
    [JsonPropertyName("componentClassLabel")] public string? ComponentClassLabel { get; init; }
    /// <summary>How much to shrink the mask before the split, from 0 to 1.</summary>
    [JsonPropertyName("erode")] public double? Erode { get; init; }
    /// <summary>How much to grow the mask before the split, from 0 to 1.</summary>
    [JsonPropertyName("dilate")] public double? Dilate { get; init; }
    /// <summary>The original mask stays in the result.</summary>
    [JsonPropertyName("keepSource")] public bool? KeepSource { get; init; }
}

/// <summary>What happens next with what a component found.</summary>
public sealed record PopForward
{
    /// <summary>What to pass on.</summary>
    [JsonPropertyName("operator")] public PopForwardOperator? Operator { get; init; }
    /// <summary>The components to run next.</summary>
    [JsonPropertyName("targets")] public required IReadOnlyList<PopComponent> Targets { get; init; }
}

/// <summary>What to pass on to the next components.</summary>
public sealed record PopForwardOperator
{
    /// <summary>Passes on objects or whole frames, all or each track's best. The select types need <see cref="Select"/>.</summary>
    [JsonPropertyName("type")] public PopForwardOperatorType? Type { get; init; }
    /// <summary>Passes on only these class labels.</summary>
    [JsonPropertyName("includeClasses")] public IReadOnlyList<string>? IncludeClasses { get; init; }
    /// <summary>How to cut objects out.</summary>
    [JsonPropertyName("crop")] public PopCrop? Crop { get; init; }
    /// <summary>How to pick the best frame of each track.</summary>
    [JsonPropertyName("select")] public PopSelect? Select { get; init; }
}

/// <summary>How a component's results are passed on.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<PopForwardOperatorType>))]
public enum PopForwardOperatorType
{
    /// <summary>Passes the whole frame.</summary>
    [JsonStringEnumMemberName("full")] Full,
    /// <summary>Passes each object, cut out of the frame.</summary>
    [JsonStringEnumMemberName("crop")] Crop,
    /// <summary>Like <see cref="Crop"/>, but passes the whole frame when there is no object.</summary>
    [JsonStringEnumMemberName("crop_with_full_fallback")] CropWithFullFallback,
    /// <summary>Passes each track's best frame, cut to the object. Only a tracking component can use it.</summary>
    [JsonStringEnumMemberName("select_crop")] SelectCrop,
    /// <summary>Passes each track's best frame, whole. Only a tracking component can use it.</summary>
    [JsonStringEnumMemberName("select_full")] SelectFull,
}

/// <summary>How to cut objects out of the frame.</summary>
public sealed record PopCrop
{
    /// <summary>How many objects of a frame to pass on, 16 by default. Not for <see cref="PopForwardOperatorType.SelectCrop"/>.</summary>
    [JsonPropertyName("maxItems")] public long? MaxItems { get; init; }
    /// <summary>How much to grow each box before the cut.</summary>
    [JsonPropertyName("boxPadding")] public double? BoxPadding { get; init; }
    /// <summary>The angle in degrees to turn each object to.</summary>
    [JsonPropertyName("orientationTargetAngle")] public double? OrientationTargetAngle { get; init; }
}

/// <summary>How to pick the best frame of each track.</summary>
public sealed record PopSelect
{
    /// <summary>How the best frame is picked. <c>most_relevant</c> is the only way.</summary>
    [JsonPropertyName("mode")] public string Mode => "most_relevant";
    /// <summary>The ability that scores each object on every frame, by name. Set at most one of this and <see cref="RelevancyModelUuid"/>.</summary>
    [JsonPropertyName("relevancyModel")] public string? RelevancyModel { get; init; }
    /// <summary>The same ability, by UUID.</summary>
    [JsonPropertyName("relevancyModelUuid")] public string? RelevancyModelUuid { get; init; }
    /// <summary>Tracks shorter than this are never picked.</summary>
    [JsonPropertyName("minTrackLengthSeconds")] public double? MinTrackLengthSeconds { get; init; }
    /// <summary>Picks a frame this often while the track lasts, instead of once at its end.</summary>
    [JsonPropertyName("intervalSeconds")] public double? IntervalSeconds { get; init; }
}

/// <summary>The depth ability whose map feeds world coordinates.</summary>
public sealed record PopDepthMap
{
    /// <summary>The ability's name or alias. Set exactly one of this and <see cref="AbilityUuid"/>.</summary>
    [JsonPropertyName("ability")] public string? Ability { get; init; }
    /// <summary>The ability's UUID.</summary>
    [JsonPropertyName("abilityUuid")] public string? AbilityUuid { get; init; }
    /// <summary>Predictions also carry the depth map and its point cloud.</summary>
    [JsonPropertyName("toWorld")] public bool? ToWorld { get; init; }
}

/// <summary>Source options every source of a Pop takes unless it sets its own.</summary>
public sealed record SourceDefaults
{
    /// <summary>Camera calibration.</summary>
    [JsonPropertyName("camera")] public Camera? Camera { get; init; }
    /// <summary>How often a video is processed: <c>1/2</c> is one frame every two seconds. Unset, every frame.</summary>
    [JsonPropertyName("fps")] public string? Fps { get; init; }
    /// <summary>The region that crops every frame.</summary>
    [JsonPropertyName("roi")] public Roi? Roi { get; init; }
    /// <summary>Pauses inference while the scene is still.</summary>
    [JsonPropertyName("motionDetect")] public bool? MotionDetect { get; init; }
    /// <summary>How readily a grid cell counts as moved, from 0 to 1.</summary>
    [JsonPropertyName("motionSensitivity")] public double? MotionSensitivity { get; init; }
    /// <summary>The share of grid cells that must move, from 0 to 1.</summary>
    [JsonPropertyName("motionThreshold")] public double? MotionThreshold { get; init; }
    /// <summary>Seconds of stillness before motion is over.</summary>
    [JsonPropertyName("motionGap")] public long? MotionGap { get; init; }
    /// <summary>Grid cells across the frame.</summary>
    [JsonPropertyName("motionGridX")] public long? MotionGridX { get; init; }
    /// <summary>Grid cells down the frame.</summary>
    [JsonPropertyName("motionGridY")] public long? MotionGridY { get; init; }
}
