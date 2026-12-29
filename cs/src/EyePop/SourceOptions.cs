using System.Text.Json.Serialization;

namespace EyePop;

/// <summary>Options for one source, sent as set. An unset one takes the Pop's default, else EyePop's.</summary>
public record SourceOptions
{
    /// <summary>Parameters for inference components, for this source.</summary>
    [JsonPropertyName("params")] public List<ComponentParams>? Params { get; init; }
    /// <summary>How often a video is processed: <c>1/2</c> is one frame every two seconds. Unset, every frame.</summary>
    [JsonPropertyName("fps")] public string? Fps { get; init; }
    /// <summary>The region that crops every frame before inference.</summary>
    [JsonPropertyName("roi")] public Roi? Roi { get; init; }
    /// <summary>Calibration of the camera that made the source.</summary>
    [JsonPropertyName("camera")] public Camera? Camera { get; init; }
    /// <summary>Overrides whether the source is live, as an RTSP or RTMP URL is by default. A slow client loses live predictions.</summary>
    [JsonPropertyName("live")] public bool? Live { get; init; }
    /// <summary>Whether the source waits its turn or takes over.</summary>
    [JsonPropertyName("mode")] public SetSourceMode? Mode { get; init; }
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
    [JsonPropertyName("outputs")] public List<Output>? Outputs { get; init; }
    /// <summary>The predictions sent back, all by default. Name only one of <see cref="SetSourceEvent.PredictionMade"/> and <see cref="SetSourceEvent.PredictionTracked"/>; a photo or group must take <see cref="SetSourceEvent.PredictionMade"/>.</summary>
    [JsonPropertyName("events")] public List<SetSourceEvent>? Events { get; init; }
    /// <summary>Keeps the recording and its predictions in a dataset. Records 3600 seconds unless <see cref="MediaCacheSeconds"/> is set, then at least 600.</summary>
    [JsonPropertyName("dataset")] public Dataset? Dataset { get; init; }
    /// <summary>Records the source and keeps the last this many seconds.</summary>
    [JsonPropertyName("mediaCacheSeconds")] public long? MediaCacheSeconds { get; init; }
    /// <summary>Encodes the recording again, with a keyframe every 2 seconds.</summary>
    [JsonPropertyName("mediaCacheReencode")] public bool? MediaCacheReencode { get; init; }
    /// <summary>How much of the frames a recording keeps where EyePop encodes it, as with <see cref="MediaCacheReencode"/> or <see cref="RecordMotionOnly"/>. <see cref="Protocol.RecordingQuality.Standard"/> by default.</summary>
    [JsonPropertyName("recordingQuality")] public RecordingQuality? RecordingQuality { get; init; }
    /// <summary>Records only around motion. Needs motion detection, from <see cref="MotionDetect"/> or the Pop, and <see cref="MediaCacheSeconds"/> or <see cref="Dataset"/>. Encodes the recording again by itself, so <see cref="MediaCacheReencode"/> cannot be false.</summary>
    [JsonPropertyName("recordMotionOnly")] public bool? RecordMotionOnly { get; init; }
    /// <summary>Seconds before motion began from which frames are looked at, 0 to 60; 0.5 by default, or what the Pop sets. Needs motion detection, from <see cref="MotionDetect"/> or the Pop.</summary>
    [JsonPropertyName("motionPreRoll")] public double? MotionPreRoll { get; init; }
    /// <summary>Seconds after motion is over through which frames are looked at, 0 to 60; 0 by default, or what the Pop sets. Needs motion detection, from <see cref="MotionDetect"/> or the Pop.</summary>
    [JsonPropertyName("motionPostRoll")] public double? MotionPostRoll { get; init; }
}
