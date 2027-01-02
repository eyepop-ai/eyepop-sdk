use serde::{Serialize, Deserialize};
use std::collections::HashMap;

/// Sets the Pop the pipeline runs. Answered with `result` once the pipeline runs it.
///
/// Asks for a `pong`.
///
/// Says the bytes of the current chunked upload, or of one group member, are complete.
///
/// Stops a source, which then ends with `end` reason `stopped`.
///
/// Asks for the graph of the running pipeline. Answered with `result`.
///
/// Asks the server to close the socket.
#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(tag = "type")]
pub enum Command {
    /// Asks for the graph of the running pipeline. Answered with `result`.
    #[serde(rename = "getGraph")]
    GetGraph {
        format: GetGraphFormat,

        id: String,

        #[serde(skip_serializing_if = "Option::is_none")]
        verbose: Option<bool>,
    },

    /// Asks for a `pong`.
    #[serde(rename = "ping")]
    Ping {
        id: String,
    },

    /// Asks the server to close the socket.
    #[serde(rename = "quit")]
    Quit {
        id: String,
    },

    /// Sets the Pop the pipeline runs. Answered with `result` once the pipeline runs it.
    #[serde(rename = "setPop")]
    SetPop {
        id: String,

        pop: Pop,
    },

    #[serde(rename = "setSource")]
    #[serde(rename_all = "camelCase")]
    SetSource {
        #[serde(skip_serializing_if = "Option::is_none")]
        asset_uuid: Option<String>,

        #[serde(skip_serializing_if = "Option::is_none")]
        camera: Option<Camera>,

        /// Keeps the recording and its predictions in a dataset. It records for 3600 seconds unless
        /// `mediaCacheSeconds` says otherwise, which then must be at least 600.
        #[serde(skip_serializing_if = "Option::is_none")]
        dataset: Option<Dataset>,

        /// The predictions sent back to you. All by default. Name only one of `prediction.made` and
        /// `prediction.tracked`. A photo or group must take `prediction.made`.
        #[serde(skip_serializing_if = "Option::is_none")]
        events: Option<Vec<SetSourceEvent>>,

        #[serde(skip_serializing_if = "Option::is_none")]
        fps: Option<String>,

        #[serde(skip_serializing_if = "Option::is_none")]
        group: Option<Vec<GroupMember>>,

        id: String,

        #[serde(skip_serializing_if = "Option::is_none")]
        live: Option<bool>,

        /// Encodes the recording again, with a keyframe every 2 seconds, for a camera that sends
        /// keyframes too rarely.
        #[serde(skip_serializing_if = "Option::is_none")]
        media_cache_reencode: Option<bool>,

        /// Records the source and keeps the recording's last this many seconds.
        #[serde(skip_serializing_if = "Option::is_none")]
        media_cache_seconds: Option<i64>,

        #[serde(skip_serializing_if = "Option::is_none")]
        mode: Option<SetSourceMode>,

        /// Runs the Pop only while something moves. A group does not take it, or any other motion
        /// option.
        #[serde(skip_serializing_if = "Option::is_none")]
        motion_detect: Option<bool>,

        /// Seconds without movement before the motion counts as over. 1 by default, or what the Pop
        /// sets.
        #[serde(skip_serializing_if = "Option::is_none")]
        motion_gap: Option<i32>,

        /// Grid cells across the frame for motion detection. 10 by default, or what the Pop sets.
        #[serde(skip_serializing_if = "Option::is_none")]
        motion_grid_x: Option<i32>,

        /// Grid cells down the frame for motion detection. 10 by default, or what the Pop sets.
        #[serde(skip_serializing_if = "Option::is_none")]
        motion_grid_y: Option<i32>,

        /// Seconds after motion is over through which frames are looked at, and recorded with
        /// `recordMotionOnly`. 0 by default, or what the Pop sets. Needs motion detection, from
        /// `motionDetect` or the Pop.
        #[serde(skip_serializing_if = "Option::is_none")]
        motion_post_roll: Option<f64>,

        /// Seconds before motion began from which frames are looked at, and recorded with
        /// `recordMotionOnly`. 0.5 by default, or what the Pop sets. Needs motion detection, from
        /// `motionDetect` or the Pop.
        #[serde(skip_serializing_if = "Option::is_none")]
        motion_pre_roll: Option<f64>,

        /// How little of a grid cell has to change for it to count as moved. Higher reacts to
        /// smaller changes. 0.75 by default, or what the Pop sets.
        #[serde(skip_serializing_if = "Option::is_none")]
        motion_sensitivity: Option<f64>,

        /// The share of grid cells that must move for the scene to count as moving. 0.01 by default,
        /// or what the Pop sets.
        #[serde(skip_serializing_if = "Option::is_none")]
        motion_threshold: Option<f64>,

        /// Webhooks that get the source's results while it lasts.
        #[serde(skip_serializing_if = "Option::is_none")]
        outputs: Option<Vec<Output>>,

        /// For a live upload of a recorded file only: plays it at its own speed instead of as fast
        /// as it is sent.
        #[serde(skip_serializing_if = "Option::is_none")]
        paced: Option<bool>,

        #[serde(skip_serializing_if = "Option::is_none")]
        params: Option<Vec<ComponentParams>>,

        /// For a live upload only: says that the media is sent as it is captured. A live upload is
        /// not paced without `paced`, so this changes nothing. Not with `paced`.
        #[serde(skip_serializing_if = "Option::is_none")]
        real_time: Option<bool>,

        /// How much of the frames a recording keeps where EyePop encodes it, as with
        /// `mediaCacheReencode` or `recordMotionOnly`: `standard` to watch back what happened,
        /// `high` for small or faint detail, such as a dataset to train on, `highest` for the
        /// faintest. `standard` by default.
        #[serde(skip_serializing_if = "Option::is_none")]
        recording_quality: Option<RecordingQuality>,

        /// Records only around motion, to the media cache or a dataset. It needs motion detection,
        /// from `motionDetect` or the Pop, and either `mediaCacheSeconds` or `dataset`. It encodes
        /// the recording again by itself, so `mediaCacheReencode` cannot be false. A group does not
        /// take it.
        #[serde(skip_serializing_if = "Option::is_none")]
        record_motion_only: Option<bool>,

        #[serde(skip_serializing_if = "Option::is_none")]
        roi: Option<Roi>,

        /// Scales the video or image down to fit inside this box before inference.
        #[serde(skip_serializing_if = "Option::is_none")]
        target_resolution: Option<TargetResolution>,

        #[serde(skip_serializing_if = "Option::is_none")]
        upload: Option<SetSourceUpload>,

        #[serde(skip_serializing_if = "Option::is_none")]
        url: Option<String>,

        /// For an upload only: `buffer` takes in the whole video before it plays, so that it can
        /// seek in it, and `stream` plays it as it arrives. A video that is not live is buffered by
        /// default. A live upload cannot be buffered.
        #[serde(skip_serializing_if = "Option::is_none")]
        video_mode: Option<VideoMode>,
    },

    /// Stops a source, which then ends with `end` reason `stopped`.
    #[serde(rename = "stopSource")]
    StopSource {
        id: String,
    },

    /// Says the bytes of the current chunked upload, or of one group member, are complete.
    #[serde(rename = "uploaded")]
    Uploaded {
        id: String,

        #[serde(skip_serializing_if = "Option::is_none")]
        member: Option<i64>,
    },
}

/// What the pipeline runs: its components, and settings for the whole pipeline.
#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct Pop {
    /// The components to run.
    pub components: Vec<PopComponent>,

    /// Source options every source of this pop takes, unless the source sets its own.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub defaults: Option<SourceDefaults>,

    /// The depth ability whose frame-level map feeds world coordinates.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub depth_map: Option<PopDepthMap>,

    /// A JSONata expression the pipeline applies to the result before it returns it.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub post_transform: Option<String>,

    /// The members this version of the SDK does not know.
    #[serde(flatten)]
    pub other: serde_json::Map<String, serde_json::Value>,
}

/// What happens next with what a component found.
#[derive(Debug, Clone, Serialize, Deserialize)]
pub struct PopForward {
    #[serde(skip_serializing_if = "Option::is_none")]
    pub operator: Option<PopForwardOperator>,

    /// The components to run next.
    pub targets: Vec<PopComponent>,

    /// The members this version of the SDK does not know.
    #[serde(flatten)]
    pub other: serde_json::Map<String, serde_json::Value>,
}

/// One step of a pop.
///
/// A component that runs an ability. Set exactly one of `ability` and `abilityUuid`.
///
/// A component that gives each object a `trackId` that stays the same from frame to frame.
/// It goes in the forward of the inference component that finds the objects.
///
/// A component that only passes frames and predictions on, to branch a pop.
///
/// A component that turns segmentation masks into contours.
///
/// A component that splits segmentation masks into the separate objects in them.
#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(tag = "type")]
pub enum PopComponent {
    /// A component that splits segmentation masks into the separate objects in them.
    #[serde(rename = "component_finder")]
    #[serde(rename_all = "camelCase")]
    ComponentFinder {
        /// The class label for each object found. The default is the label of the object it came
        /// from.
        #[serde(skip_serializing_if = "Option::is_none")]
        component_class_label: Option<String>,

        /// How much to grow the mask before the split, from 0 to 1.
        #[serde(skip_serializing_if = "Option::is_none")]
        dilate: Option<f64>,

        /// How much to shrink the mask before the split, from 0 to 1.
        #[serde(skip_serializing_if = "Option::is_none")]
        erode: Option<f64>,

        #[serde(skip_serializing_if = "Option::is_none")]
        forward: Option<PopForward>,

        /// The component's id, unique within the pop. The pipeline numbers the components that leave
        /// it out.
        #[serde(skip_serializing_if = "Option::is_none")]
        id: Option<i64>,

        /// When true, the original mask stays in the result.
        #[serde(skip_serializing_if = "Option::is_none")]
        keep_source: Option<bool>,

        /// The members this version of the SDK does not know.
        #[serde(flatten)]
        other: serde_json::Map<String, serde_json::Value>,
    },

    /// A component that turns segmentation masks into contours.
    #[serde(rename = "contour_finder")]
    #[serde(rename_all = "camelCase")]
    ContourFinder {
        /// Drops contours smaller than this fraction of the source. Only `polygon` and `all_pixels`
        /// use it.
        #[serde(skip_serializing_if = "Option::is_none")]
        area_threshold: Option<f64>,

        /// The shape to fit. The default is `polygon`.
        #[serde(skip_serializing_if = "Option::is_none")]
        contour_type: Option<ContourType>,

        #[serde(skip_serializing_if = "Option::is_none")]
        forward: Option<PopForward>,

        /// The component's id, unique within the pop. The pipeline numbers the components that leave
        /// it out.
        #[serde(skip_serializing_if = "Option::is_none")]
        id: Option<i64>,

        /// The members this version of the SDK does not know.
        #[serde(flatten)]
        other: serde_json::Map<String, serde_json::Value>,
    },

    /// A component that only passes frames and predictions on, to branch a pop.
    #[serde(rename = "forward")]
    Forward {
        #[serde(skip_serializing_if = "Option::is_none")]
        forward: Option<PopForward>,

        /// The component's id, unique within the pop. The pipeline numbers the components that leave
        /// it out.
        #[serde(skip_serializing_if = "Option::is_none")]
        id: Option<i64>,

        /// The members this version of the SDK does not know.
        #[serde(flatten)]
        other: serde_json::Map<String, serde_json::Value>,
    },

    /// A component that runs an ability. Set exactly one of `ability` and `abilityUuid`.
    #[serde(rename = "inference")]
    #[serde(rename_all = "camelCase")]
    Inference {
        /// The ability's name and version, such as `eyepop.person:latest`.
        #[serde(skip_serializing_if = "Option::is_none")]
        ability: Option<String>,

        /// The ability's UUID.
        #[serde(skip_serializing_if = "Option::is_none")]
        ability_uuid: Option<String>,

        /// A name put on every prediction of this component, to tell components apart.
        #[serde(skip_serializing_if = "Option::is_none")]
        category_name: Option<String>,

        /// Keeps only predictions with these class labels.
        #[serde(skip_serializing_if = "Option::is_none")]
        classes: Option<Vec<String>>,

        /// Drops predictions below this confidence, from 0 to 1.
        #[serde(skip_serializing_if = "Option::is_none")]
        confidence_threshold: Option<f64>,

        #[serde(skip_serializing_if = "Option::is_none")]
        forward: Option<PopForward>,

        /// When true, the predictions feed the next components but are left out of the result.
        #[serde(skip_serializing_if = "Option::is_none")]
        hidden: Option<bool>,

        /// The component's id, unique within the pop. Component parameters name it to set values for
        /// one source.
        #[serde(skip_serializing_if = "Option::is_none")]
        id: Option<i64>,

        /// What to run the ability for. Most pops leave it out, and the ability decides.
        #[serde(skip_serializing_if = "Option::is_none")]
        inference_types: Option<Vec<InferenceType>>,

        /// When true, one object can have several class labels.
        #[serde(skip_serializing_if = "Option::is_none")]
        multi_class: Option<bool>,

        /// Drops objects smaller than this fraction of the frame.
        #[serde(skip_serializing_if = "Option::is_none")]
        object_area_threshold: Option<f64>,

        /// Parameters for the ability, such as the `prompts` of an open-vocabulary one.
        #[serde(skip_serializing_if = "Option::is_none")]
        params: Option<HashMap<String, Option<serde_json::Value>>>,

        /// How many frames a second of a video this component looks at, as a fraction such as `3/2`.
        #[serde(skip_serializing_if = "Option::is_none")]
        target_fps: Option<String>,

        /// Keeps only this many predictions, the ones with the highest confidence.
        #[serde(skip_serializing_if = "Option::is_none")]
        top_k: Option<i64>,

        /// Keeps only this many classes for each prediction.
        #[serde(skip_serializing_if = "Option::is_none")]
        top_k_classes: Option<i64>,

        /// When true, this component's points also carry world coordinates. The pop needs a
        /// `depthMap`.
        #[serde(skip_serializing_if = "Option::is_none")]
        to_world: Option<bool>,

        /// For an ability that looks at a span of video: the length of each chunk.
        #[serde(skip_serializing_if = "Option::is_none")]
        video_chunk_length_seconds: Option<f64>,

        /// The share of a chunk that the next one repeats, below 0.5. Repeated frames are billed
        /// again. A negative share is left out between chunks.
        #[serde(skip_serializing_if = "Option::is_none")]
        video_chunk_overlap: Option<f64>,

        /// The members this version of the SDK does not know.
        #[serde(flatten)]
        other: serde_json::Map<String, serde_json::Value>,
    },

    /// A component that gives each object a `trackId` that stays the same from frame to frame.
    /// It goes in the forward of the inference component that finds the objects.
    #[serde(rename = "tracking")]
    #[serde(rename_all = "camelCase")]
    Tracking {
        /// When true, a track can change class.
        #[serde(skip_serializing_if = "Option::is_none")]
        agnostic: Option<bool>,

        /// BoT-SORT only. Looks count only for a pair that differs by at most this.
        #[serde(skip_serializing_if = "Option::is_none")]
        appearance_threshold: Option<f64>,

        /// DeepSORT only. How much a new class confidence counts against the track's own, from 0 to
        /// 1.
        #[serde(skip_serializing_if = "Option::is_none")]
        class_beta: Option<f64>,

        /// DeepSORT only. What a track's class confidence is multiplied by on a frame without its
        /// object, from 0 to 1.
        #[serde(skip_serializing_if = "Option::is_none")]
        class_gamma: Option<f64>,

        /// DeepSORT only. When true, a track holds on to its class.
        #[serde(skip_serializing_if = "Option::is_none")]
        class_hysteresis: Option<bool>,

        /// DeepSORT only. The classes a track can hold on to. The default is every class.
        #[serde(skip_serializing_if = "Option::is_none")]
        class_hysteresis_allowed_classes: Option<Vec<String>>,

        /// DeepSORT only. The confidence at which a track takes a class.
        #[serde(skip_serializing_if = "Option::is_none")]
        class_hysteresis_high_threshold: Option<f64>,

        /// DeepSORT only. The confidence below which a track lets go of its class.
        #[serde(skip_serializing_if = "Option::is_none")]
        class_hysteresis_low_threshold: Option<f64>,

        /// DeepSORT only. How many frames a track keeps its class at least.
        #[serde(skip_serializing_if = "Option::is_none")]
        class_hysteresis_min_hold_frames: Option<i64>,

        /// DeepSORT only. When true, an uncertain object moves its track less.
        #[serde(skip_serializing_if = "Option::is_none")]
        downweight_low_confidence_detections: Option<bool>,

        #[serde(skip_serializing_if = "Option::is_none")]
        forward: Option<PopForward>,

        /// BoT-SORT only. When true, confidence counts in the first match.
        #[serde(skip_serializing_if = "Option::is_none")]
        fuse_first_associate: Option<bool>,

        /// The component's id, unique within the pop. The pipeline numbers the components that leave
        /// it out.
        #[serde(skip_serializing_if = "Option::is_none")]
        id: Option<i64>,

        /// DeepSORT only. The smallest overlap that joins an object to a track.
        #[serde(skip_serializing_if = "Option::is_none")]
        iou_threshold: Option<f64>,

        /// BoT-SORT only. The loosest match for a confident object, as 1 minus the overlap.
        #[serde(skip_serializing_if = "Option::is_none")]
        match_threshold: Option<f64>,

        /// How long a track is kept after its object was last seen.
        #[serde(skip_serializing_if = "Option::is_none")]
        max_age_seconds: Option<f64>,

        /// DeepSORT only. Measurement noise of the box's area.
        #[serde(skip_serializing_if = "Option::is_none")]
        measurement_noise_area: Option<f64>,

        /// DeepSORT only. Measurement noise of the box's aspect ratio.
        #[serde(skip_serializing_if = "Option::is_none")]
        measurement_noise_aspect_ratio: Option<f64>,

        /// DeepSORT only. Measurement noise of the box's centre, across.
        #[serde(skip_serializing_if = "Option::is_none")]
        measurement_noise_cx: Option<f64>,

        /// DeepSORT only. Measurement noise of the box's centre, down.
        #[serde(skip_serializing_if = "Option::is_none")]
        measurement_noise_cy: Option<f64>,

        /// DeepSORT only. How the objects move.
        #[serde(skip_serializing_if = "Option::is_none")]
        motion_model: Option<MotionModel>,

        /// BoT-SORT only. The confidence an object needs to start a track.
        #[serde(skip_serializing_if = "Option::is_none")]
        new_track_threshold: Option<f64>,

        /// BoT-SORT only. When true, an object has a `trackId` from the first frame, not the second.
        #[serde(skip_serializing_if = "Option::is_none")]
        output_unconfirmed: Option<bool>,

        /// DeepSORT only. How long a track keeps moving after its object was last seen.
        #[serde(skip_serializing_if = "Option::is_none")]
        prediction_horizon_seconds: Option<f64>,

        /// DeepSORT only. Process noise of the acceleration.
        #[serde(skip_serializing_if = "Option::is_none")]
        process_noise_acceleration: Option<f64>,

        /// DeepSORT only. Process noise of the box's aspect ratio.
        #[serde(skip_serializing_if = "Option::is_none")]
        process_noise_aspect_ratio: Option<f64>,

        /// DeepSORT only. Process noise of the box's centre.
        #[serde(skip_serializing_if = "Option::is_none")]
        process_noise_position: Option<f64>,

        /// DeepSORT only. Process noise of the box's area.
        #[serde(skip_serializing_if = "Option::is_none")]
        process_noise_scale: Option<f64>,

        /// DeepSORT only. Process noise of the velocity.
        #[serde(skip_serializing_if = "Option::is_none")]
        process_noise_velocity: Option<f64>,

        /// BoT-SORT only. Looks count only for a pair whose 1 minus the overlap is at most this.
        #[serde(skip_serializing_if = "Option::is_none")]
        proximity_threshold: Option<f64>,

        /// The ability that recognises an object by its looks, by name. Set at most one of this and
        /// `reidModelUuid`.
        #[serde(skip_serializing_if = "Option::is_none")]
        reid_model: Option<String>,

        /// The same ability, by UUID.
        #[serde(skip_serializing_if = "Option::is_none")]
        reid_model_uuid: Option<String>,

        /// BoT-SORT only. The loosest match for an uncertain object, as 1 minus the overlap.
        #[serde(skip_serializing_if = "Option::is_none")]
        second_match_threshold: Option<f64>,

        /// DeepSORT only. The smallest likeness that joins an object to a track.
        #[serde(skip_serializing_if = "Option::is_none")]
        sim_threshold: Option<f64>,

        /// When true, this component's points also carry world coordinates. The pop needs a
        /// `depthMap`.
        #[serde(skip_serializing_if = "Option::is_none")]
        to_world: Option<bool>,

        /// The tracker to use. Each one refuses the settings of the other. Left out, the settings
        /// decide.
        #[serde(skip_serializing_if = "Option::is_none")]
        tracker: Option<Tracker>,

        /// BoT-SORT only. All of its settings for one kind of scene. A setting you give yourself
        /// wins.
        #[serde(skip_serializing_if = "Option::is_none")]
        tracker_mode: Option<TrackerMode>,

        /// BoT-SORT only. Objects above this confidence are matched first.
        #[serde(skip_serializing_if = "Option::is_none")]
        track_high_threshold: Option<f64>,

        /// BoT-SORT only. Objects at or below this confidence are ignored.
        #[serde(skip_serializing_if = "Option::is_none")]
        track_low_threshold: Option<f64>,

        /// BoT-SORT only. How much looks count when a track is confirmed. More than 0.
        #[serde(skip_serializing_if = "Option::is_none")]
        unconfirmed_embedding_scale: Option<f64>,

        /// BoT-SORT only. The loosest match that confirms a track seen on one frame.
        #[serde(skip_serializing_if = "Option::is_none")]
        unconfirmed_match_threshold: Option<f64>,

        /// BoT-SORT only. When true, looks count in a match. Needs `reidModel` or `reidModelUuid`.
        #[serde(skip_serializing_if = "Option::is_none")]
        use_embeddings: Option<bool>,

        /// The members this version of the SDK does not know.
        #[serde(flatten)]
        other: serde_json::Map<String, serde_json::Value>,
    },
}

/// The shape to fit. The default is `polygon`.
#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "snake_case")]
pub enum ContourType {
    #[serde(rename = "all_pixels")]
    AllPixels,

    Polygon,

    #[serde(rename = "convex_hull")]
    ConvexHull,

    #[serde(rename = "hough_circles")]
    HoughCircles,

    Circle,

    Triangle,

    Rectangle,
}

/// DeepSORT only. How the objects move.
#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "snake_case")]
pub enum MotionModel {
    #[serde(rename = "random_walk")]
    RandomWalk,

    #[serde(rename = "constant_velocity")]
    ConstantVelocity,

    #[serde(rename = "constant_acceleration")]
    ConstantAcceleration,
}

/// The tracker to use. Each one refuses the settings of the other. Left out, the settings
/// decide.
#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "snake_case")]
pub enum Tracker {
    Deepsort,

    Botsort,
}

/// BoT-SORT only. All of its settings for one kind of scene. A setting you give yourself
/// wins.
#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "snake_case")]
pub enum TrackerMode {
    #[serde(rename = "small_or_crowded")]
    SmallOrCrowded,

    #[serde(rename = "large_and_sparse")]
    LargeAndSparse,
}

/// What to pass on to the next components.
#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct PopForwardOperator {
    #[serde(skip_serializing_if = "Option::is_none")]
    pub crop: Option<PopCrop>,

    /// Passes on only objects with these class labels.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub include_classes: Option<Vec<String>>,

    #[serde(skip_serializing_if = "Option::is_none")]
    pub select: Option<PopSelect>,

    /// `crop` passes each object, cut out of the frame. `full` passes the whole frame.
    /// `crop_with_full_fallback` passes the whole frame when there is no object. The two
    /// `select` kinds pass the best frame of each track, and only a tracking component can use
    /// them.
    #[serde(rename = "type")]
    #[serde(skip_serializing_if = "Option::is_none")]
    pub pop_forward_operator_type: Option<OperatorType>,

    /// The members this version of the SDK does not know.
    #[serde(flatten)]
    pub other: serde_json::Map<String, serde_json::Value>,
}

/// How to cut objects out of the frame.
#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct PopCrop {
    /// How much to grow each box before the cut.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub box_padding: Option<f64>,

    /// How many objects of a frame to pass on. The default is 16. Not for `select_crop`.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub max_items: Option<i64>,

    /// The angle, in degrees, to turn each object to.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub orientation_target_angle: Option<f64>,

    /// The members this version of the SDK does not know.
    #[serde(flatten)]
    pub other: serde_json::Map<String, serde_json::Value>,
}

/// `crop` passes each object, cut out of the frame. `full` passes the whole frame.
/// `crop_with_full_fallback` passes the whole frame when there is no object. The two
/// `select` kinds pass the best frame of each track, and only a tracking component can use
/// them.
#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "snake_case")]
pub enum OperatorType {
    Full,

    Crop,

    #[serde(rename = "crop_with_full_fallback")]
    CropWithFullFallback,

    #[serde(rename = "select_crop")]
    SelectCrop,

    #[serde(rename = "select_full")]
    SelectFull,
}

/// How to pick the best frame of each track. `select_crop` and `select_full` need it.
#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct PopSelect {
    /// Picks a frame this often while the track lasts, instead of once at its end.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub interval_seconds: Option<f64>,

    /// Tracks shorter than this are never picked.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub min_track_length_seconds: Option<f64>,

    #[serde(skip_serializing_if = "Option::is_none")]
    pub mode: Option<SelectMode>,

    /// The ability that scores each object on every frame, by name. Set at most one of this and
    /// `relevancyModelUuid`.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub relevancy_model: Option<String>,

    /// The same ability, by UUID.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub relevancy_model_uuid: Option<String>,

    /// The members this version of the SDK does not know.
    #[serde(flatten)]
    pub other: serde_json::Map<String, serde_json::Value>,
}

#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "snake_case")]
pub enum SelectMode {
    #[serde(rename = "most_relevant")]
    MostRelevant,
}

#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "snake_case")]
pub enum InferenceType {
    #[serde(rename = "image_classification")]
    ImageClassification,

    #[serde(rename = "object_detection")]
    ObjectDetection,

    #[serde(rename = "key_points")]
    KeyPoints,

    Ocr,

    Mesh,

    #[serde(rename = "feature_vector")]
    FeatureVector,

    #[serde(rename = "semantic_segmentation")]
    SemanticSegmentation,

    Segmentation,

    Raw,
}

/// Source options every source of this pop takes, unless the source sets its own.
///
/// Source options a pop applies to every source. A source's own options replace them.
#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct SourceDefaults {
    #[serde(skip_serializing_if = "Option::is_none")]
    pub camera: Option<Camera>,

    /// How often a video or live stream is processed, as a fraction string: `1/1` is one frame
    /// per second, `1/2` one every two seconds. Unset, every frame is processed.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub fps: Option<String>,

    /// Whether to pause inference while the scene is still.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub motion_detect: Option<bool>,

    /// Seconds of stillness before motion counts as over.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub motion_gap: Option<i64>,

    /// Grid cells across the frame.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub motion_grid_x: Option<i64>,

    /// Grid cells down the frame.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub motion_grid_y: Option<i64>,

    /// Seconds after motion is over through which frames are looked at, and recorded with a
    /// source's `recordMotionOnly`. 0 by default. Only for a source with motion detection.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub motion_post_roll: Option<f64>,

    /// Seconds before motion began from which frames are looked at, and recorded with a source's
    /// `recordMotionOnly`. 0.5 by default. Only for a source with motion detection.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub motion_pre_roll: Option<f64>,

    /// How readily a grid cell counts as moved, from 0.0 to 1.0.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub motion_sensitivity: Option<f64>,

    /// The fraction of grid cells that must have moved to count as motion, from 0.0 to 1.0.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub motion_threshold: Option<f64>,

    #[serde(skip_serializing_if = "Option::is_none")]
    pub roi: Option<Roi>,

    /// The members this version of the SDK does not know.
    #[serde(flatten)]
    pub other: serde_json::Map<String, serde_json::Value>,
}

/// Calibration of the camera that made a source, used to turn depth into world coordinates.
/// Exactly one of the intrinsics and the horizontal field of view describes the lens.
#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct Camera {
    /// OpenCV Brown-Conrady lens distortion coefficients. All zero, which is also the default,
    /// is a rectilinear lens.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub distortion: Option<CameraDistortion>,

    /// Where the camera stands in the world, as a camera-to-world pose. Without it, world
    /// coordinates are in the camera's own frame.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub extrinsics: Option<CameraExtrinsics>,

    /// Horizontal field of view in degrees, above 0 and below 180. A shorthand for the
    /// intrinsics.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub hfov_degrees: Option<f64>,

    /// The lens as a pinhole model. The values are fractions of the frame, not pixels.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub intrinsics: Option<CameraIntrinsics>,

    /// The members this version of the SDK does not know.
    #[serde(flatten)]
    pub other: serde_json::Map<String, serde_json::Value>,
}

/// OpenCV Brown-Conrady lens distortion coefficients. All zero, which is also the default,
/// is a rectilinear lens.
#[derive(Debug, Clone, Serialize, Deserialize)]
pub struct CameraDistortion {
    /// First radial coefficient.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub k1: Option<f64>,

    /// Second radial coefficient.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub k2: Option<f64>,

    /// Third radial coefficient.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub k3: Option<f64>,

    /// First tangential coefficient.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub p1: Option<f64>,

    /// Second tangential coefficient.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub p2: Option<f64>,

    /// The members this version of the SDK does not know.
    #[serde(flatten)]
    pub other: serde_json::Map<String, serde_json::Value>,
}

/// Where the camera stands in the world, as a camera-to-world pose. Without it, world
/// coordinates are in the camera's own frame.
#[derive(Debug, Clone, Serialize, Deserialize)]
pub struct CameraExtrinsics {
    /// The camera's rotation as a unit quaternion.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub rotation: Option<CameraExtrinsicsRotation>,

    /// Where the camera sits, in metres.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub translation: Option<CameraExtrinsicsTranslation>,

    /// The members this version of the SDK does not know.
    #[serde(flatten)]
    pub other: serde_json::Map<String, serde_json::Value>,
}

/// The camera's rotation as a unit quaternion.
#[derive(Debug, Clone, Serialize, Deserialize)]
pub struct CameraExtrinsicsRotation {
    /// Scalar part of the quaternion.
    pub w: f64,

    /// X part of the quaternion.
    pub x: f64,

    /// Y part of the quaternion.
    pub y: f64,

    /// Z part of the quaternion.
    pub z: f64,

    /// The members this version of the SDK does not know.
    #[serde(flatten)]
    pub other: serde_json::Map<String, serde_json::Value>,
}

/// Where the camera sits, in metres.
#[derive(Debug, Clone, Serialize, Deserialize)]
pub struct CameraExtrinsicsTranslation {
    /// X position in metres.
    pub x: f64,

    /// Y position in metres.
    pub y: f64,

    /// Z position in metres.
    pub z: f64,

    /// The members this version of the SDK does not know.
    #[serde(flatten)]
    pub other: serde_json::Map<String, serde_json::Value>,
}

/// The lens as a pinhole model. The values are fractions of the frame, not pixels.
#[derive(Debug, Clone, Serialize, Deserialize)]
pub struct CameraIntrinsics {
    /// Principal point across the frame, as a fraction of the width from 0 to 1. A centred lens
    /// is 0.5.
    pub cx: f64,

    /// Principal point down the frame, as a fraction of the height from 0 to 1. A centred lens
    /// is 0.5.
    pub cy: f64,

    /// Focal length as a fraction of the frame width.
    pub fx: f64,

    /// Focal length as a fraction of the frame height.
    pub fy: f64,

    /// The members this version of the SDK does not know.
    #[serde(flatten)]
    pub other: serde_json::Map<String, serde_json::Value>,
}

/// A region that crops every frame before inference. Coordinates are source pixels, with the
/// origin at the top left of the frame.
///
/// A rectangular region.
///
/// A region bounded by a ring of points.
#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(tag = "type")]
pub enum Roi {
    /// A region bounded by a ring of points.
    #[serde(rename = "contour")]
    Contour {
        /// The ring's points, in order.
        points: Vec<RoiContourPoint>,
    },

    /// A rectangular region.
    #[serde(rename = "rectangle")]
    Rectangle {
        /// Height, in source pixels.
        height: f64,

        /// Width, in source pixels.
        width: f64,

        /// Left edge, in source pixels.
        x: f64,

        /// Top edge, in source pixels.
        y: f64,
    },
}

/// A point of a contour region.
#[derive(Debug, Clone, Serialize, Deserialize)]
pub struct RoiContourPoint {
    /// Distance from the left edge, in source pixels.
    pub x: f64,

    /// Distance from the top edge, in source pixels.
    pub y: f64,

    /// The members this version of the SDK does not know.
    #[serde(flatten)]
    pub other: serde_json::Map<String, serde_json::Value>,
}

/// The depth ability whose frame-level map feeds world coordinates.
///
/// The depth ability that makes the frame-level depth map for world coordinates. Set exactly
/// one of the ability's name and its UUID.
#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct PopDepthMap {
    /// The depth ability's name or alias.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub ability: Option<String>,

    /// The depth ability's UUID.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub ability_uuid: Option<String>,

    /// When true, each prediction also carries the depth map, with its world-coordinate point
    /// cloud.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub to_world: Option<bool>,

    /// The members this version of the SDK does not know.
    #[serde(flatten)]
    pub other: serde_json::Map<String, serde_json::Value>,
}

/// Keeps the recording and its predictions in a dataset. It records for 3600 seconds unless
/// `mediaCacheSeconds` says otherwise, which then must be at least 600.
///
/// The dataset that keeps a source's recording and predictions.
#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct Dataset {
    /// Attaches the predictions to the recording as its annotation. True by default.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub annotate: Option<bool>,

    /// Labels the annotation `pop:<popName>`. At most 128 bytes: a letter or digit first, then
    /// letters, digits, `.`, `_`, `+` and `-`. A short hash of the Pop by default.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub pop_name: Option<String>,

    /// Your own stable id for the camera or stream, to group its runs. At most 255 characters,
    /// no control characters.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub stream_id: Option<String>,

    /// The stream's name. At most 255 characters, no control characters, and only with
    /// `streamId`.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub stream_name: Option<String>,

    /// The dataset's UUID.
    pub uuid: String,

    /// The members this version of the SDK does not know.
    #[serde(flatten)]
    pub other: serde_json::Map<String, serde_json::Value>,
}

#[derive(Debug, Clone, Serialize, Deserialize)]
pub enum SetSourceEvent {
    #[serde(rename = "prediction.made")]
    PredictionMade,

    #[serde(rename = "prediction.tracked")]
    PredictionTracked,

    #[serde(rename = "prediction.selected")]
    PredictionSelected,
}

#[derive(Debug, Clone, Serialize, Deserialize)]
pub struct GroupMember {
    #[serde(skip_serializing_if = "Option::is_none")]
    pub url: Option<String>,

    #[serde(skip_serializing_if = "Option::is_none")]
    pub upload: Option<GroupMemberUploadUpload>,

    /// The members this version of the SDK does not know.
    #[serde(flatten)]
    pub other: serde_json::Map<String, serde_json::Value>,
}

#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct GroupMemberUploadUpload {
    #[serde(skip_serializing_if = "Option::is_none")]
    pub bytes: Option<i64>,

    pub content_type: String,

    /// The members this version of the SDK does not know.
    #[serde(flatten)]
    pub other: serde_json::Map<String, serde_json::Value>,
}

#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "snake_case")]
pub enum SetSourceMode {
    Queue,

    Preempt,
}

/// Where a source's results go, besides to you.
#[derive(Debug, Clone, Serialize, Deserialize)]
pub struct Output {
    /// Sends several events in one request.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub batch: Option<OutputBatch>,

    /// False turns the output off. True by default.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub enabled: Option<bool>,

    /// What the output takes. `stream.status_changed` is the source's start and end. All but
    /// `prediction.tracked` by default. Name only one of `prediction.made` and
    /// `prediction.tracked`.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub events: Option<Vec<OutputEvent>>,

    /// How much of each event is sent. `full` by default.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub format: Option<OutputFormat>,

    /// Names the output in warnings. Each output of a source needs its own.
    pub name: String,

    /// How many events wait for delivery before the oldest is dropped. 0 or left out means 1000.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub queue: Option<i32>,

    /// How a failed delivery is tried again.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub retry: Option<OutputRetry>,

    #[serde(rename = "type")]
    pub output_type: OutputType,

    /// Where the events are sent.
    pub webhook: Webhook,

    /// The members this version of the SDK does not know.
    #[serde(flatten)]
    pub other: serde_json::Map<String, serde_json::Value>,
}

/// Sends several events in one request.
///
/// Sends events as JSON arrays instead of one for each request.
#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct OutputBatch {
    /// The longest an event waits for its batch to fill, such as `'5s'`. 1 second by default, 1
    /// minute at most.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub max_delay: Option<String>,

    /// The most events in one request.
    pub max_events: i32,

    /// The members this version of the SDK does not know.
    #[serde(flatten)]
    pub other: serde_json::Map<String, serde_json::Value>,
}

#[derive(Debug, Clone, Serialize, Deserialize)]
pub enum OutputEvent {
    #[serde(rename = "prediction.made")]
    PredictionMade,

    #[serde(rename = "prediction.tracked")]
    PredictionTracked,

    #[serde(rename = "prediction.selected")]
    PredictionSelected,

    #[serde(rename = "stream.status_changed")]
    StreamStatusChanged,
}

/// How much of each event is sent. `full` by default.
#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub enum OutputFormat {
    Full,

    #[serde(rename = "envelopeOnly")]
    EnvelopeOnly,

    #[serde(rename = "contentOnly")]
    ContentOnly,
}

#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "snake_case")]
pub enum OutputType {
    Webhook,
}

/// How a failed delivery is tried again.
///
/// How a delivery that fails is tried again.
#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct OutputRetry {
    /// How long after the first try an event is dropped. 10 minutes by default, 1 hour at most.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub give_up_after: Option<String>,

    /// The first wait before trying again, such as `'1s'`, which is the default.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub initial_backoff: Option<String>,

    /// The longest wait between tries. 60 seconds by default, and not less than `initialBackoff`.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub max_backoff: Option<String>,

    /// The members this version of the SDK does not know.
    #[serde(flatten)]
    pub other: serde_json::Map<String, serde_json::Value>,
}

/// Where the events are sent.
///
/// Where a webhook output sends its events.
#[derive(Debug, Clone, Serialize, Deserialize)]
pub struct Webhook {
    /// Headers sent with each request, such as `Authorization`.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub headers: Option<HashMap<String, String>>,

    /// How long one request may take, such as `'10s'`.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub timeout: Option<String>,

    /// The `http` or `https` address that events are sent to.
    pub url: String,

    /// The members this version of the SDK does not know.
    #[serde(flatten)]
    pub other: serde_json::Map<String, serde_json::Value>,
}

/// Parameters for one inference component, set for one source.
#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct ComponentParams {
    /// The id of the inference component the values are for.
    pub component_id: i64,

    /// The parameter values, as a JSON object.
    pub values: HashMap<String, Option<serde_json::Value>>,

    /// The members this version of the SDK does not know.
    #[serde(flatten)]
    pub other: serde_json::Map<String, serde_json::Value>,
}

/// How much of the frames a recording keeps where EyePop encodes it, as with
/// `mediaCacheReencode` or `recordMotionOnly`: `standard` to watch back what happened,
/// `high` for small or faint detail, such as a dataset to train on, `highest` for the
/// faintest. `standard` by default.
#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "snake_case")]
pub enum RecordingQuality {
    Standard,

    High,

    Highest,
}

/// Scales the video or image down to fit inside this box before inference.
///
/// A box that frames are scaled down to fit inside. The aspect ratio is kept, nothing is
/// scaled up, and a scaled frame has square pixels and even sides.
#[derive(Debug, Clone, Serialize, Deserialize)]
pub struct TargetResolution {
    /// Height of the box in pixels.
    pub height: i32,

    /// Width of the box in pixels.
    pub width: i32,

    /// The members this version of the SDK does not know.
    #[serde(flatten)]
    pub other: serde_json::Map<String, serde_json::Value>,
}

#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct SetSourceUpload {
    pub content_type: String,

    /// The members this version of the SDK does not know.
    #[serde(flatten)]
    pub other: serde_json::Map<String, serde_json::Value>,
}

/// For an upload only: `buffer` takes in the whole video before it plays, so that it can
/// seek in it, and `stream` plays it as it arrives. A video that is not live is buffered by
/// default. A live upload cannot be buffered.
#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "snake_case")]
pub enum VideoMode {
    Buffer,

    Stream,
}

#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "snake_case")]
pub enum GetGraphFormat {
    Dot,

    Png,

    Pdf,
}

/// The answer to a command. Its other members depend on the command.
///
/// A chunked upload may send its bytes, up to `credit`.
///
/// A chunked upload may send `bytes` more. Never dropped.
///
/// The pipeline began to play the source.
///
/// A prediction for one processed frame of the source.
///
/// Live sources only: the pipeline dropped predictions because the client read too slowly.
///
/// The compute the source's remote calls used so far. Each message carries the total so
/// far.
///
/// What a source waits for, such as a model that is still starting. Sent when it changes.
///
/// Something about a source that does not stop it, such as an output that drops events or a
/// livestream that loses frames.
///
/// The source ended.
#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(tag = "type")]
pub enum Message {
    /// A chunked upload may send `bytes` more. Never dropped.
    #[serde(rename = "credit")]
    Credit {
        #[serde(skip_serializing_if = "Option::is_none")]
        bytes: Option<i64>,

        id: String,

        #[serde(skip_serializing_if = "Option::is_none")]
        member: Option<i64>,
    },

    #[serde(rename = "done")]
    Done,

    /// Live sources only: the pipeline dropped predictions because the client read too slowly.
    #[serde(rename = "dropped")]
    Dropped {
        /// The number of predictions dropped.
        #[serde(skip_serializing_if = "Option::is_none")]
        count: Option<i64>,

        /// The id of the source the message belongs to.
        id: String,
    },

    /// The source ended.
    #[serde(rename = "end")]
    #[serde(rename_all = "camelCase")]
    End {
        /// Frames the pipeline dropped of a live source to keep up, 0 included. Absent for a source
        /// that is not live.
        #[serde(skip_serializing_if = "Option::is_none")]
        dropped_frames: Option<i64>,

        /// The id of the source the message belongs to.
        id: String,

        /// Text for the reason, when the pipeline gives one.
        #[serde(skip_serializing_if = "Option::is_none")]
        message: Option<String>,

        /// Milli compute units the source's remote calls used in all. Absent when none.
        #[serde(skip_serializing_if = "Option::is_none")]
        milli_compute_units: Option<i64>,

        /// Why the source ended.
        reason: EndMessageReason,
    },

    #[serde(rename = "error")]
    Error {
        error: String,

        #[serde(skip_serializing_if = "Option::is_none")]
        id: Option<String>,

        #[serde(skip_serializing_if = "Option::is_none")]
        message: Option<String>,
    },

    #[serde(rename = "pong")]
    Pong {
        id: String,
    },

    /// A prediction for one processed frame of the source.
    #[serde(rename = "prediction")]
    Prediction {
        /// The id of the source the message belongs to.
        id: String,

        prediction: Prediction,
    },

    /// The answer to a command. Its other members depend on the command.
    #[serde(rename = "result")]
    PurpleResult {
        id: String,
    },

    /// A chunked upload may send its bytes, up to `credit`.
    #[serde(rename = "send")]
    Send {
        #[serde(skip_serializing_if = "Option::is_none")]
        credit: Option<i64>,

        id: String,

        #[serde(skip_serializing_if = "Option::is_none")]
        member: Option<i64>,
    },

    /// The pipeline began to play the source.
    #[serde(rename = "start")]
    #[serde(rename_all = "camelCase")]
    Start {
        /// The id of the source the message belongs to.
        id: String,

        /// On a source that records to the media cache: the id that reads the recording back.
        #[serde(skip_serializing_if = "Option::is_none")]
        media_id: Option<String>,
    },

    /// What a source waits for, such as a model that is still starting. Sent when it changes.
    #[serde(rename = "status")]
    Status {
        /// The ability that waits, when one does.
        #[serde(skip_serializing_if = "Option::is_none")]
        ability: Option<String>,

        /// The id of the source the message belongs to.
        id: String,

        /// The same, in words for people.
        #[serde(skip_serializing_if = "Option::is_none")]
        message: Option<String>,

        /// What the source waits for: queued, scaling, warming or processing for a VLM ability. New
        /// states may come.
        state: String,
    },

    /// The compute the source's remote calls used so far. Each message carries the total so far.
    #[serde(rename = "usage")]
    #[serde(rename_all = "camelCase")]
    Usage {
        /// The id of the source the message belongs to.
        id: String,

        /// Milli compute units used so far.
        #[serde(skip_serializing_if = "Option::is_none")]
        milli_compute_units: Option<i64>,
    },

    /// Something about a source that does not stop it, such as an output that drops events or a
    /// livestream that loses frames.
    #[serde(rename = "warning")]
    Warning {
        /// The id of the source the message belongs to.
        id: String,

        /// What the warning is about, such as its code and what was measured.
        #[serde(skip_serializing_if = "Option::is_none")]
        info: Option<HashMap<String, Option<serde_json::Value>>>,

        /// The warning, in words for people.
        #[serde(skip_serializing_if = "Option::is_none")]
        message: Option<String>,
    },
}

/// One processed frame, prediction format v4. Every member is optional and unknown members
/// are kept. The raw output, features and embeddings are not typed: they stay in the
/// original JSON.
#[derive(Debug, Clone, Serialize, Deserialize)]
pub struct Prediction {
    /// When the media was captured, as the pipeline reports it. Present only when the source
    /// gives it.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub captured_at: Option<i64>,

    /// Labels for the frame as a whole.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub classes: Option<Vec<PredictedClass>>,

    /// Compute units the frame's remote calls used, in whole units. Absent when they used none.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub compute_units: Option<f64>,

    /// The frame-level depth map.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub depth: Option<Depth>,

    /// Further results of the abilities, as raw JSON objects. The SDK does not type them.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub details: Option<Vec<HashMap<String, Option<serde_json::Value>>>>,

    /// The length of media this prediction covers, as the pipeline reports it.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub duration: Option<i64>,

    /// Groups of key points found in the frame.
    #[serde(rename = "keyPoints")]
    #[serde(skip_serializing_if = "Option::is_none")]
    pub key_points: Option<Vec<PredictedKeyPoints>>,

    /// Meshes found in the frame.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub meshes: Option<Vec<PredictedMesh>>,

    /// The same in milli compute units.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub milli_compute_units: Option<i64>,

    /// The motion the frame belongs to, on a source with motion detection.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub motions: Option<Vec<Motion>>,

    /// The objects found in the frame.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub objects: Option<Vec<PredictedObject>>,

    /// A media-specific offset. For video, the frame number.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub offset: Option<i64>,

    /// The timestamp in seconds.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub seconds: Option<f64>,

    /// True on a selected prediction. It describes an earlier frame and arrives after later
    /// ones, so skip it when counting frames. The track id of its selected object links it to
    /// the predictions of that track.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub selected: Option<bool>,

    /// Height in pixels of the coordinate system of every coordinate in this prediction: the
    /// source frame.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub source_height: Option<i64>,

    /// Identifies the source media, as the pipeline reports it.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub source_id: Option<String>,

    /// Width in pixels of the coordinate system of every coordinate in this prediction: the
    /// source frame.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub source_width: Option<i64>,

    /// Text found in the frame.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub texts: Option<Vec<PredictedText>>,

    /// When the frame occurs, in nanoseconds from the start of the media.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub timestamp: Option<i64>,

    /// Model token sequences found in the frame.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub tokens: Option<Vec<PredictedTokens>>,

    /// Tracks that started or ended at this frame.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub track_events: Option<Vec<TrackEvent>>,

    /// The members this version of the SDK does not know.
    #[serde(flatten)]
    pub other: serde_json::Map<String, serde_json::Value>,
}

/// A label with a confidence.
#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct PredictedClass {
    /// The category of the label.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub category: Option<String>,

    /// The label.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub class_label: Option<String>,

    /// The model's confidence.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub confidence: Option<f64>,

    /// The members this version of the SDK does not know.
    #[serde(flatten)]
    pub other: serde_json::Map<String, serde_json::Value>,
}

/// The frame-level depth map.
///
/// A frame-level depth map. The values and the world coordinates are base64 text. Semantic
/// is an open string, so a value a newer pipeline adds is kept.
#[derive(Debug, Clone, Serialize, Deserialize)]
pub struct Depth {
    /// Height of the map, in pixels.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub height: Option<i64>,

    /// What the values mean. An open string.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub semantic: Option<String>,

    /// The map's values, as base64 text.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub values: Option<String>,

    /// Width of the map, in pixels.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub width: Option<i64>,

    /// World coordinates of the map's pixels, as base64 text. Present when the pop's depth map
    /// sets to-world.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub world: Option<String>,

    /// The members this version of the SDK does not know.
    #[serde(flatten)]
    pub other: serde_json::Map<String, serde_json::Value>,
}

/// A group of key points, such as the joints of one body.
#[derive(Debug, Clone, Serialize, Deserialize)]
pub struct PredictedKeyPoints {
    /// The category of the group.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub category: Option<String>,

    /// The model's confidence for the group.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub confidence: Option<f64>,

    /// The key points, with coordinates in source pixels.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub points: Option<Vec<PredictedKeyPoint>>,

    /// The members this version of the SDK does not know.
    #[serde(flatten)]
    pub other: serde_json::Map<String, serde_json::Value>,
}

/// One key point. Its coordinates are in source pixels, with the origin at the top left of
/// the frame.
///
/// A point in source pixels, with the origin at the top left of the frame. Z is
/// model-relative depth; the world coordinates are in metres and absent for a point the
/// pipeline could not place.
#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct PredictedKeyPoint {
    /// The category of the key point.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub category: Option<String>,

    /// The key point's name.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub class_label: Option<String>,

    /// The model's confidence.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub confidence: Option<f64>,

    /// Whether the key point is visible.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub visible: Option<bool>,

    /// X in metres. Absent for a point the pipeline could not place.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub world_x: Option<f64>,

    /// Y in metres. Absent for a point the pipeline could not place.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub world_y: Option<f64>,

    /// Z in metres. Absent for a point the pipeline could not place.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub world_z: Option<f64>,

    /// Distance from the left edge of the frame, in source pixels.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub x: Option<f64>,

    /// Distance from the top edge of the frame, in source pixels.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub y: Option<f64>,

    /// Model-relative depth.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub z: Option<f64>,

    /// The members this version of the SDK does not know.
    #[serde(flatten)]
    pub other: serde_json::Map<String, serde_json::Value>,
}

/// A mesh of points. Its coordinates are in source pixels, with the origin at the top left
/// of the frame.
#[derive(Debug, Clone, Serialize, Deserialize)]
pub struct PredictedMesh {
    /// The category of the mesh.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub category: Option<String>,

    /// The model's confidence for the mesh.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub confidence: Option<f64>,

    /// The mesh's points.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub points: Option<Vec<Point>>,

    /// The members this version of the SDK does not know.
    #[serde(flatten)]
    pub other: serde_json::Map<String, serde_json::Value>,
}

/// A point in source pixels, with the origin at the top left of the frame. Z is
/// model-relative depth; the world coordinates are in metres and absent for a point the
/// pipeline could not place.
#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct Point {
    /// X in metres. Absent for a point the pipeline could not place.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub world_x: Option<f64>,

    /// Y in metres. Absent for a point the pipeline could not place.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub world_y: Option<f64>,

    /// Z in metres. Absent for a point the pipeline could not place.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub world_z: Option<f64>,

    /// Distance from the left edge of the frame, in source pixels.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub x: Option<f64>,

    /// Distance from the top edge of the frame, in source pixels.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub y: Option<f64>,

    /// Model-relative depth.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub z: Option<f64>,

    /// The members this version of the SDK does not know.
    #[serde(flatten)]
    pub other: serde_json::Map<String, serde_json::Value>,
}

/// A stretch of motion in the media.
#[derive(Debug, Clone, Serialize, Deserialize)]
pub struct Motion {
    /// When the motion began, in nanoseconds from the start of the media.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub begin_timestamp: Option<i64>,

    /// When the motion was over, in nanoseconds from the start of the media. Absent while it
    /// lasts.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub finished_timestamp: Option<i64>,

    /// The members this version of the SDK does not know.
    #[serde(flatten)]
    pub other: serde_json::Map<String, serde_json::Value>,
}

/// An object found in a frame. Its box is in source pixels, with the origin at the top left
/// of the frame. Results for the object nest inside it.
#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct PredictedObject {
    /// The category of the result.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub category: Option<String>,

    /// Further labels for the object.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub classes: Option<Vec<PredictedClass>>,

    /// The object's class, such as person.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub class_label: Option<String>,

    /// The model's confidence.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub confidence: Option<f64>,

    /// The object's contours, in source pixels.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub contours: Option<Vec<Contour>>,

    /// Further results of the abilities, as raw JSON objects. The SDK does not type them.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub details: Option<Vec<HashMap<String, Option<serde_json::Value>>>>,

    /// The pipeline's global id for the object, when it assigns one.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub global_object_id: Option<i64>,

    /// Height of the bounding box, in source pixels.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub height: Option<f64>,

    /// Groups of key points found on the object.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub key_points: Option<Vec<PredictedKeyPoints>>,

    /// The object's segmentation mask.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub mask: Option<Mask>,

    /// Meshes found on the object.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub meshes: Option<Vec<PredictedMesh>>,

    /// Objects found inside this object.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub objects: Option<Vec<PredictedObject>>,

    /// The object's orientation, as the pipeline reports it.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub orientation: Option<f64>,

    /// The object's outline, as points in source pixels.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub outline: Option<Vec<Point>>,

    /// Text found in the object.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub texts: Option<Vec<PredictedText>>,

    /// The track the object belongs to, when the pipeline tracks it. It stays the same across
    /// frames.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub track_id: Option<i64>,

    /// Width of the bounding box, in source pixels.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub width: Option<f64>,

    /// Left edge of the bounding box, in source pixels.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub x: Option<f64>,

    /// Top edge of the bounding box, in source pixels.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub y: Option<f64>,

    /// The members this version of the SDK does not know.
    #[serde(flatten)]
    pub other: serde_json::Map<String, serde_json::Value>,
}

/// A closed outline of points in source pixels, with optional holes.
#[derive(Debug, Clone, Serialize, Deserialize)]
pub struct Contour {
    /// Inner rings cut out of the contour, each a list of points.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub cutouts: Option<Vec<Vec<Point>>>,

    /// The points of the outer ring, in order.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub points: Option<Vec<Point>>,

    /// The members this version of the SDK does not know.
    #[serde(flatten)]
    pub other: serde_json::Map<String, serde_json::Value>,
}

/// The object's segmentation mask.
///
/// The bitmap and the world coordinates are base64 text.
#[derive(Debug, Clone, Serialize, Deserialize)]
pub struct Mask {
    /// The bitmap, as base64 text.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub bitmap: Option<String>,

    /// Height of the bitmap, in pixels.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub height: Option<i64>,

    /// Bytes per row of the bitmap.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub stride: Option<i64>,

    /// Width of the bitmap, in pixels.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub width: Option<i64>,

    /// World coordinates of the mask pixels, as base64 text.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub world: Option<String>,

    /// The members this version of the SDK does not know.
    #[serde(flatten)]
    pub other: serde_json::Map<String, serde_json::Value>,
}

/// Text read from a frame or an object.
#[derive(Debug, Clone, Serialize, Deserialize)]
pub struct PredictedText {
    /// The category of the text.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub category: Option<String>,

    /// The model's confidence.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub confidence: Option<f64>,

    /// The text.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub text: Option<String>,

    /// The members this version of the SDK does not know.
    #[serde(flatten)]
    pub other: serde_json::Map<String, serde_json::Value>,
}

/// A sequence of model tokens. The SDK does not decode them.
#[derive(Debug, Clone, Serialize, Deserialize)]
pub struct PredictedTokens {
    /// The category of the tokens.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub category: Option<String>,

    /// The model's confidence.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub confidence: Option<f64>,

    /// The token ids as the server reports them, raw and not decoded by the SDK.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub tokens: Option<Vec<i64>>,

    /// The members this version of the SDK does not know.
    #[serde(flatten)]
    pub other: serde_json::Map<String, serde_json::Value>,
}

/// A track that started or ended at a frame.
#[derive(Debug, Clone, Serialize, Deserialize)]
pub struct TrackEvent {
    /// When the track ended, in nanoseconds. Absent when not known.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub ended_at: Option<i64>,

    /// True when the track ended.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub is_ended: Option<bool>,

    /// When the track started, in nanoseconds. Absent when not known.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub started_at: Option<i64>,

    /// The track's id, as the track id of its objects.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub track_id: Option<i64>,

    /// The members this version of the SDK does not know.
    #[serde(flatten)]
    pub other: serde_json::Map<String, serde_json::Value>,
}

/// Why the source ended.
#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "snake_case")]
pub enum EndMessageReason {
    Eos,

    Error,

    Preempted,

    Stopped,
}

/// One answer of a run, in the same shape for every source.
#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct RunResult {
    /// The compute units used. For a video or a livestream, the total EyePop has reported so
    /// far, which can lag behind: the first results may show 0, and `end` gives the total EyePop
    /// reported for the run.
    pub compute_units: f64,

    /// Why an item of a list failed. Only in a list, on an item that failed.
    pub error: Option<serde_json::Value>,

    /// The recording the predictions belong to. Only from a source that records. A livestream
    /// that reconnects starts a new recording, with a new id.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub media_id: Option<String>,

    pub predictions: Vec<Prediction>,

    /// What was passed in: a photo, a group or `media`, alone or with its options.
    pub source: Option<serde_json::Value>,

    /// The members this version of the SDK does not know.
    #[serde(flatten)]
    pub other: serde_json::Map<String, serde_json::Value>,
}

/// What a run waits for, or a warning about it.
#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct RunStatus {
    /// The ability that waits, when one does.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub ability: Option<String>,

    /// For `dropped`: how many predictions EyePop left out.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub count: Option<i64>,

    /// For `retrying`: why the last try failed.
    pub error: Option<serde_json::Value>,

    /// For `warning`: what the warning is about, as EyePop sent it, such as its code and what
    /// was measured.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub info: Option<HashMap<String, Option<serde_json::Value>>>,

    /// For `recording`: the id that reads the recording back.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub media_id: Option<String>,

    /// EyePop's words for the state, when it sent some.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub message: Option<String>,

    /// For `retrying`: how long the SDK waits before the next try.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub retry_in_ms: Option<f64>,

    /// One of the known states of `statusState`, or one that EyePop adds later.
    pub state: String,

    /// The members this version of the SDK does not know.
    #[serde(flatten)]
    pub other: serde_json::Map<String, serde_json::Value>,
}

/// How a run ended.
#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct RunEnd {
    /// The compute units EyePop reported for the run, or so far after `stop()`. A dropped
    /// connection can leave out its last few seconds.
    pub compute_units: f64,

    /// For a livestream: the frames EyePop skipped to keep up, as far as it reported them, over
    /// every reconnect. Absent when it reported none.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub dropped_frames: Option<i64>,

    /// `eos` when the run reached its end.
    pub reason: RunEndReason,

    /// The members this version of the SDK does not know.
    #[serde(flatten)]
    pub other: serde_json::Map<String, serde_json::Value>,
}

/// `eos` when the run reached its end.
#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "snake_case")]
pub enum RunEndReason {
    Eos,

    Stopped,

    Preempted,
}

/// Settings for one run or pipeline. Whatever is left out comes from the environment, then
/// from the defaults.
#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct Config {
    /// The account to use, when the key can use several. Defaults to `EYEPOP_ACCOUNT_UUID`.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub account_uuid: Option<String>,

    /// Defaults to `EYEPOP_API_KEY`.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub api_key: Option<String>,

    /// Defaults to `EYEPOP_AUTH_URL`, then to the one that matches `pipelineUrl`.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub auth_url: Option<String>,

    /// Any EyePop JWT, such as a login's. Used instead of the API key.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub jwt: Option<String>,

    /// Defaults to `EYEPOP_URL`, then to production.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub pipeline_url: Option<String>,

    /// How long the SDK keeps trying a photo or the start of a video before it gives the last
    /// error. 15 minutes by default. A livestream keeps trying until it is stopped. One try
    /// takes at most 3 minutes, or `timeoutMs` if that is shorter, not counting the time a photo
    /// of a list waits in line or a video file uploads.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub timeout_ms: Option<f64>,

    /// The members this version of the SDK does not know.
    #[serde(flatten)]
    pub other: serde_json::Map<String, serde_json::Value>,
}
