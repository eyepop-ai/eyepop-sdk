/**
 * Sets the Pop the pipeline runs. Answered with `result` once the pipeline runs it.
 *
 * Asks for a `pong`.
 *
 * Says the bytes of the current chunked upload, or of one group member, are complete.
 *
 * Stops a source, which then ends with `end` reason `stopped`.
 *
 * Asks for the graph of the running pipeline. Answered with `result`.
 *
 * Asks the server to close the socket.
 */
export type Command = SetPop | Ping | SetSource | Uploaded | StopSource | GetGraph | Quit;

/**
 * Sets the Pop the pipeline runs. Answered with `result` once the pipeline runs it.
 */
export interface SetPop {
    id:   string;
    pop:  Pop;
    type: "setPop";
}

/**
 * What the pipeline runs: its components, and settings for the whole pipeline.
 */
export interface Pop {
    /**
     * The components to run.
     */
    components: PopComponent[];
    /**
     * Source options every source of this pop takes, unless the source sets its own.
     */
    defaults?: SourceDefaults;
    /**
     * The depth ability whose frame-level map feeds world coordinates.
     */
    depthMap?: PopDepthMap;
    /**
     * A JSONata expression the pipeline applies to the result before it returns it.
     */
    postTransform?: string;
}

/**
 * A component that splits segmentation masks into the separate objects in them.
 */
export interface ComponentFinderComponent {
    /**
     * The class label for each object found. The default is the label of the object it came
     * from.
     */
    componentClassLabel?: string;
    /**
     * How much to grow the mask before the split, from 0 to 1.
     */
    dilate?: number;
    /**
     * How much to shrink the mask before the split, from 0 to 1.
     */
    erode?:   number;
    forward?: PopForward;
    /**
     * The component's id, unique within the pop. The pipeline numbers the components that leave
     * it out.
     */
    id?: number;
    /**
     * When true, the original mask stays in the result.
     */
    keepSource?: boolean;
    type:        "component_finder";
}

/**
 * A component that turns segmentation masks into contours.
 */
export interface ContourFinderComponent {
    /**
     * Drops contours smaller than this fraction of the source. Only `polygon` and `all_pixels`
     * use it.
     */
    areaThreshold?: number;
    /**
     * The shape to fit. The default is `polygon`.
     */
    contourType?: ContourType;
    forward?:     PopForward;
    /**
     * The component's id, unique within the pop. The pipeline numbers the components that leave
     * it out.
     */
    id?:  number;
    type: "contour_finder";
}

/**
 * A component that only passes frames and predictions on, to branch a pop.
 */
export interface ForwardComponent {
    forward?: PopForward;
    /**
     * The component's id, unique within the pop. The pipeline numbers the components that leave
     * it out.
     */
    id?:  number;
    type: "forward";
}

/**
 * A component that gives each object a `trackId` that stays the same from frame to frame.
 * It goes in the forward of the inference component that finds the objects.
 */
export interface TrackingComponent {
    /**
     * When true, a track can change class.
     */
    agnostic?: boolean;
    /**
     * BoT-SORT only. Looks count only for a pair that differs by at most this.
     */
    appearanceThreshold?: number;
    /**
     * DeepSORT only. How much a new class confidence counts against the track's own, from 0 to
     * 1.
     */
    classBeta?: number;
    /**
     * DeepSORT only. What a track's class confidence is multiplied by on a frame without its
     * object, from 0 to 1.
     */
    classGamma?: number;
    /**
     * DeepSORT only. When true, a track holds on to its class.
     */
    classHysteresis?: boolean;
    /**
     * DeepSORT only. The classes a track can hold on to. The default is every class.
     */
    classHysteresisAllowedClasses?: string[];
    /**
     * DeepSORT only. The confidence at which a track takes a class.
     */
    classHysteresisHighThreshold?: number;
    /**
     * DeepSORT only. The confidence below which a track lets go of its class.
     */
    classHysteresisLowThreshold?: number;
    /**
     * DeepSORT only. How many frames a track keeps its class at least.
     */
    classHysteresisMinHoldFrames?: number;
    /**
     * DeepSORT only. When true, an uncertain object moves its track less.
     */
    downweightLowConfidenceDetections?: boolean;
    forward?:                           PopForward;
    /**
     * BoT-SORT only. When true, confidence counts in the first match.
     */
    fuseFirstAssociate?: boolean;
    /**
     * The component's id, unique within the pop. The pipeline numbers the components that leave
     * it out.
     */
    id?: number;
    /**
     * DeepSORT only. The smallest overlap that joins an object to a track.
     */
    iouThreshold?: number;
    /**
     * BoT-SORT only. The loosest match for a confident object, as 1 minus the overlap.
     */
    matchThreshold?: number;
    /**
     * How long a track is kept after its object was last seen.
     */
    maxAgeSeconds?: number;
    /**
     * DeepSORT only. Measurement noise of the box's area.
     */
    measurementNoiseArea?: number;
    /**
     * DeepSORT only. Measurement noise of the box's aspect ratio.
     */
    measurementNoiseAspectRatio?: number;
    /**
     * DeepSORT only. Measurement noise of the box's centre, across.
     */
    measurementNoiseCx?: number;
    /**
     * DeepSORT only. Measurement noise of the box's centre, down.
     */
    measurementNoiseCy?: number;
    /**
     * DeepSORT only. How the objects move.
     */
    motionModel?: MotionModel;
    /**
     * BoT-SORT only. The confidence an object needs to start a track.
     */
    newTrackThreshold?: number;
    /**
     * BoT-SORT only. When true, an object has a `trackId` from the first frame, not the second.
     */
    outputUnconfirmed?: boolean;
    /**
     * DeepSORT only. How long a track keeps moving after its object was last seen.
     */
    predictionHorizonSeconds?: number;
    /**
     * DeepSORT only. Process noise of the acceleration.
     */
    processNoiseAcceleration?: number;
    /**
     * DeepSORT only. Process noise of the box's aspect ratio.
     */
    processNoiseAspectRatio?: number;
    /**
     * DeepSORT only. Process noise of the box's centre.
     */
    processNoisePosition?: number;
    /**
     * DeepSORT only. Process noise of the box's area.
     */
    processNoiseScale?: number;
    /**
     * DeepSORT only. Process noise of the velocity.
     */
    processNoiseVelocity?: number;
    /**
     * BoT-SORT only. Looks count only for a pair whose 1 minus the overlap is at most this.
     */
    proximityThreshold?: number;
    /**
     * The ability that recognises an object by its looks, by name. Set at most one of this and
     * `reidModelUuid`.
     */
    reidModel?: string;
    /**
     * The same ability, by UUID.
     */
    reidModelUuid?: string;
    /**
     * BoT-SORT only. The loosest match for an uncertain object, as 1 minus the overlap.
     */
    secondMatchThreshold?: number;
    /**
     * DeepSORT only. The smallest likeness that joins an object to a track.
     */
    simThreshold?: number;
    /**
     * When true, this component's points also carry world coordinates. The pop needs a
     * `depthMap`.
     */
    toWorld?: boolean;
    /**
     * The tracker to use. Each one refuses the settings of the other. Left out, the settings
     * decide.
     */
    tracker?: Tracker;
    /**
     * BoT-SORT only. All of its settings for one kind of scene. A setting you give yourself
     * wins.
     */
    trackerMode?: TrackerMode;
    /**
     * BoT-SORT only. Objects above this confidence are matched first.
     */
    trackHighThreshold?: number;
    /**
     * BoT-SORT only. Objects at or below this confidence are ignored.
     */
    trackLowThreshold?: number;
    type:               "tracking";
    /**
     * BoT-SORT only. How much looks count when a track is confirmed. More than 0.
     */
    unconfirmedEmbeddingScale?: number;
    /**
     * BoT-SORT only. The loosest match that confirms a track seen on one frame.
     */
    unconfirmedMatchThreshold?: number;
    /**
     * BoT-SORT only. When true, looks count in a match. Needs `reidModel` or `reidModelUuid`.
     */
    useEmbeddings?: boolean;
}

/**
 * What happens next with what a component found.
 */
export interface PopForward {
    operator?: PopForwardOperator;
    /**
     * The components to run next.
     */
    targets: PopComponent[];
}

/**
 * A component that runs an ability. Set exactly one of `ability` and `abilityUuid`.
 */
export interface InferenceComponent {
    /**
     * The ability's name and version, such as `eyepop.person:latest`.
     */
    ability?: string;
    /**
     * The ability's UUID.
     */
    abilityUuid?: string;
    /**
     * A name put on every prediction of this component, to tell components apart.
     */
    categoryName?: string;
    /**
     * Keeps only predictions with these class labels.
     */
    classes?: string[];
    /**
     * Drops predictions below this confidence, from 0 to 1.
     */
    confidenceThreshold?: number;
    forward?:             PopForward;
    /**
     * When true, the predictions feed the next components but are left out of the result.
     */
    hidden?: boolean;
    /**
     * The component's id, unique within the pop. Component parameters name it to set values for
     * one source.
     */
    id?: number;
    /**
     * What to run the ability for. Most pops leave it out, and the ability decides.
     */
    inferenceTypes?: InferenceType[];
    /**
     * When true, one object can have several class labels.
     */
    multiClass?: boolean;
    /**
     * Drops objects smaller than this fraction of the frame.
     */
    objectAreaThreshold?: number;
    /**
     * Parameters for the ability, such as the `prompts` of an open-vocabulary one.
     */
    params?: { [key: string]: unknown };
    /**
     * How many frames a second of a video this component looks at, as a fraction such as `3/2`.
     */
    targetFps?: string;
    /**
     * Keeps only this many predictions, the ones with the highest confidence.
     */
    topK?: number;
    /**
     * Keeps only this many classes for each prediction.
     */
    topKClasses?: number;
    /**
     * When true, this component's points also carry world coordinates. The pop needs a
     * `depthMap`.
     */
    toWorld?: boolean;
    type:     "inference";
    /**
     * For an ability that looks at a span of video: the length of each chunk.
     */
    videoChunkLengthSeconds?: number;
    /**
     * The share of a chunk that the next one repeats, below 0.5. Repeated frames are billed
     * again. A negative share is left out between chunks.
     */
    videoChunkOverlap?: number;
}

/**
 * One step of a pop.
 *
 * A component that runs an ability. Set exactly one of `ability` and `abilityUuid`.
 *
 * A component that gives each object a `trackId` that stays the same from frame to frame.
 * It goes in the forward of the inference component that finds the objects.
 *
 * A component that only passes frames and predictions on, to branch a pop.
 *
 * A component that turns segmentation masks into contours.
 *
 * A component that splits segmentation masks into the separate objects in them.
 */
export type PopComponent = InferenceComponent | TrackingComponent | ForwardComponent | ContourFinderComponent | ComponentFinderComponent;

/**
 * The shape to fit. The default is `polygon`.
 */
export type ContourType = "all_pixels" | "polygon" | "convex_hull" | "hough_circles" | "circle" | "triangle" | "rectangle";

/**
 * DeepSORT only. How the objects move.
 */
export type MotionModel = "random_walk" | "constant_velocity" | "constant_acceleration";

/**
 * The tracker to use. Each one refuses the settings of the other. Left out, the settings
 * decide.
 */
export type Tracker = "deepsort" | "botsort";

/**
 * BoT-SORT only. All of its settings for one kind of scene. A setting you give yourself
 * wins.
 */
export type TrackerMode = "small_or_crowded" | "large_and_sparse";

/**
 * What to pass on to the next components.
 */
export interface PopForwardOperator {
    crop?: PopCrop;
    /**
     * Passes on only objects with these class labels.
     */
    includeClasses?: string[];
    select?:         PopSelect;
    /**
     * `crop` passes each object, cut out of the frame. `full` passes the whole frame.
     * `crop_with_full_fallback` passes the whole frame when there is no object. The two
     * `select` kinds pass the best frame of each track, and only a tracking component can use
     * them.
     */
    type?: OperatorType;
}

/**
 * How to cut objects out of the frame.
 */
export interface PopCrop {
    /**
     * How much to grow each box before the cut.
     */
    boxPadding?: number;
    /**
     * How many objects of a frame to pass on. The default is 16. Not for `select_crop`.
     */
    maxItems?: number;
    /**
     * The angle, in degrees, to turn each object to.
     */
    orientationTargetAngle?: number;
}

/**
 * How to pick the best frame of each track. `select_crop` and `select_full` need it.
 */
export interface PopSelect {
    /**
     * Picks a frame this often while the track lasts, instead of once at its end.
     */
    intervalSeconds?: number;
    /**
     * Tracks shorter than this are never picked.
     */
    minTrackLengthSeconds?: number;
    mode?:                  SelectMode;
    /**
     * The ability that scores each object on every frame, by name. Set at most one of this and
     * `relevancyModelUuid`.
     */
    relevancyModel?: string;
    /**
     * The same ability, by UUID.
     */
    relevancyModelUuid?: string;
}

export type SelectMode = "most_relevant";

/**
 * `crop` passes each object, cut out of the frame. `full` passes the whole frame.
 * `crop_with_full_fallback` passes the whole frame when there is no object. The two
 * `select` kinds pass the best frame of each track, and only a tracking component can use
 * them.
 */
export type OperatorType = "full" | "crop" | "crop_with_full_fallback" | "select_crop" | "select_full";

export type InferenceType = "image_classification" | "object_detection" | "key_points" | "ocr" | "mesh" | "feature_vector" | "semantic_segmentation" | "segmentation" | "raw";

/**
 * Source options every source of this pop takes, unless the source sets its own.
 *
 * Source options a pop applies to every source. A source's own options replace them.
 */
export interface SourceDefaults {
    camera?: Camera;
    /**
     * How often a video or live stream is processed, as a fraction string: `1/1` is one frame
     * per second, `1/2` one every two seconds. Unset, every frame is processed.
     */
    fps?: string;
    /**
     * Whether to pause inference while the scene is still.
     */
    motionDetect?: boolean;
    /**
     * Seconds of stillness before motion counts as over.
     */
    motionGap?: number;
    /**
     * Grid cells across the frame.
     */
    motionGridX?: number;
    /**
     * Grid cells down the frame.
     */
    motionGridY?: number;
    /**
     * Seconds after motion is over through which frames are looked at, and recorded with a
     * source's `recordMotionOnly`. 0 by default. Only for a source with motion detection.
     */
    motionPostRoll?: number;
    /**
     * Seconds before motion began from which frames are looked at, and recorded with a source's
     * `recordMotionOnly`. 0.5 by default. Only for a source with motion detection.
     */
    motionPreRoll?: number;
    /**
     * How readily a grid cell counts as moved, from 0.0 to 1.0.
     */
    motionSensitivity?: number;
    /**
     * The fraction of grid cells that must have moved to count as motion, from 0.0 to 1.0.
     */
    motionThreshold?: number;
    roi?:             Roi;
}

/**
 * Calibration of the camera that made a source, used to turn depth into world coordinates.
 * Exactly one of the intrinsics and the horizontal field of view describes the lens.
 */
export interface Camera {
    /**
     * OpenCV Brown-Conrady lens distortion coefficients. All zero, which is also the default,
     * is a rectilinear lens.
     */
    distortion?: CameraDistortion;
    /**
     * Where the camera stands in the world, as a camera-to-world pose. Without it, world
     * coordinates are in the camera's own frame.
     */
    extrinsics?: CameraExtrinsics;
    /**
     * Horizontal field of view in degrees, above 0 and below 180. A shorthand for the
     * intrinsics.
     */
    hfovDegrees?: number;
    /**
     * The lens as a pinhole model. The values are fractions of the frame, not pixels.
     */
    intrinsics?: CameraIntrinsics;
}

/**
 * OpenCV Brown-Conrady lens distortion coefficients. All zero, which is also the default,
 * is a rectilinear lens.
 */
export interface CameraDistortion {
    /**
     * First radial coefficient.
     */
    k1?: number;
    /**
     * Second radial coefficient.
     */
    k2?: number;
    /**
     * Third radial coefficient.
     */
    k3?: number;
    /**
     * First tangential coefficient.
     */
    p1?: number;
    /**
     * Second tangential coefficient.
     */
    p2?: number;
}

/**
 * Where the camera stands in the world, as a camera-to-world pose. Without it, world
 * coordinates are in the camera's own frame.
 */
export interface CameraExtrinsics {
    /**
     * The camera's rotation as a unit quaternion.
     */
    rotation?: CameraExtrinsicsRotation;
    /**
     * Where the camera sits, in metres.
     */
    translation?: CameraExtrinsicsTranslation;
}

/**
 * The camera's rotation as a unit quaternion.
 */
export interface CameraExtrinsicsRotation {
    /**
     * Scalar part of the quaternion.
     */
    w: number;
    /**
     * X part of the quaternion.
     */
    x: number;
    /**
     * Y part of the quaternion.
     */
    y: number;
    /**
     * Z part of the quaternion.
     */
    z: number;
}

/**
 * Where the camera sits, in metres.
 */
export interface CameraExtrinsicsTranslation {
    /**
     * X position in metres.
     */
    x: number;
    /**
     * Y position in metres.
     */
    y: number;
    /**
     * Z position in metres.
     */
    z: number;
}

/**
 * The lens as a pinhole model. The values are fractions of the frame, not pixels.
 */
export interface CameraIntrinsics {
    /**
     * Principal point across the frame, as a fraction of the width from 0 to 1. A centred lens
     * is 0.5.
     */
    cx: number;
    /**
     * Principal point down the frame, as a fraction of the height from 0 to 1. A centred lens
     * is 0.5.
     */
    cy: number;
    /**
     * Focal length as a fraction of the frame width.
     */
    fx: number;
    /**
     * Focal length as a fraction of the frame height.
     */
    fy: number;
}

/**
 * A region that crops every frame before inference. Coordinates are source pixels, with the
 * origin at the top left of the frame.
 *
 * A rectangular region.
 *
 * A region bounded by a ring of points.
 */
export type Roi = RoiRectangle | RoiContour;

/**
 * A rectangular region.
 */
export interface RoiRectangle {
    /**
     * Height, in source pixels.
     */
    height: number;
    type:   "rectangle";
    /**
     * Width, in source pixels.
     */
    width: number;
    /**
     * Left edge, in source pixels.
     */
    x: number;
    /**
     * Top edge, in source pixels.
     */
    y: number;
}

/**
 * A region bounded by a ring of points.
 */
export interface RoiContour {
    /**
     * The ring's points, in order.
     */
    points: RoiContourPoint[];
    type:   "contour";
}

/**
 * A point of a contour region.
 */
export interface RoiContourPoint {
    /**
     * Distance from the left edge, in source pixels.
     */
    x: number;
    /**
     * Distance from the top edge, in source pixels.
     */
    y: number;
}

/**
 * The depth ability whose frame-level map feeds world coordinates.
 *
 * The depth ability that makes the frame-level depth map for world coordinates. Set exactly
 * one of the ability's name and its UUID.
 */
export interface PopDepthMap {
    /**
     * The depth ability's name or alias.
     */
    ability?: string;
    /**
     * The depth ability's UUID.
     */
    abilityUuid?: string;
    /**
     * When true, each prediction also carries the depth map, with its world-coordinate point
     * cloud.
     */
    toWorld?: boolean;
}

/**
 * Asks for a `pong`.
 */
export interface Ping {
    id:   string;
    type: "ping";
}

export interface SetSource {
    assetUuid?: string;
    camera?:    Camera;
    /**
     * Keeps the recording and its predictions in a dataset. It records for 3600 seconds unless
     * `mediaCacheSeconds` says otherwise, which then must be at least 600.
     */
    dataset?: Dataset;
    /**
     * The predictions sent back to you. All by default. Name only one of `prediction.made` and
     * `prediction.tracked`. A photo or group must take `prediction.made`.
     */
    events?: SetSourceEvent[];
    fps?:    string;
    group?:  GroupMember[];
    id:      string;
    live?:   boolean;
    /**
     * Encodes the recording again, with a keyframe every 2 seconds, for a camera that sends
     * keyframes too rarely.
     */
    mediaCacheReencode?: boolean;
    /**
     * Records the source and keeps the recording's last this many seconds.
     */
    mediaCacheSeconds?: number;
    mode?:              SetSourceMode;
    /**
     * Runs the Pop only while something moves. A group does not take it, or any other motion
     * option.
     */
    motionDetect?: boolean;
    /**
     * Seconds without movement before the motion counts as over. 1 by default, or what the Pop
     * sets.
     */
    motionGap?: number;
    /**
     * Grid cells across the frame for motion detection. 10 by default, or what the Pop sets.
     */
    motionGridX?: number;
    /**
     * Grid cells down the frame for motion detection. 10 by default, or what the Pop sets.
     */
    motionGridY?: number;
    /**
     * Seconds after motion is over through which frames are looked at, and recorded with
     * `recordMotionOnly`. 0 by default, or what the Pop sets. Needs motion detection, from
     * `motionDetect` or the Pop.
     */
    motionPostRoll?: number;
    /**
     * Seconds before motion began from which frames are looked at, and recorded with
     * `recordMotionOnly`. 0.5 by default, or what the Pop sets. Needs motion detection, from
     * `motionDetect` or the Pop.
     */
    motionPreRoll?: number;
    /**
     * How little of a grid cell has to change for it to count as moved. Higher reacts to
     * smaller changes. 0.75 by default, or what the Pop sets.
     */
    motionSensitivity?: number;
    /**
     * The share of grid cells that must move for the scene to count as moving. 0.01 by default,
     * or what the Pop sets.
     */
    motionThreshold?: number;
    /**
     * Webhooks that get the source's results while it lasts.
     */
    outputs?: Output[];
    /**
     * For a live upload of a recorded file only: plays it at its own speed instead of as fast
     * as it is sent.
     */
    paced?:  boolean;
    params?: ComponentParams[];
    /**
     * For a live upload only: says that the media is sent as it is captured. A live upload is
     * not paced without `paced`, so this changes nothing. Not with `paced`.
     */
    realTime?: boolean;
    /**
     * How much of the frames a recording keeps where EyePop encodes it, as with
     * `mediaCacheReencode` or `recordMotionOnly`: `standard` to watch back what happened,
     * `high` for small or faint detail, such as a dataset to train on, `highest` for the
     * faintest. `standard` by default.
     */
    recordingQuality?: RecordingQuality;
    /**
     * Records only around motion, to the media cache or a dataset. It needs motion detection,
     * from `motionDetect` or the Pop, and either `mediaCacheSeconds` or `dataset`. It encodes
     * the recording again by itself, so `mediaCacheReencode` cannot be false. A group does not
     * take it.
     */
    recordMotionOnly?: boolean;
    roi?:              Roi;
    /**
     * Scales the video or image down to fit inside this box before inference.
     */
    targetResolution?: TargetResolution;
    type:              "setSource";
    upload?:           SetSourceUpload;
    url?:              string;
    /**
     * For an upload only: `buffer` takes in the whole video before it plays, so that it can
     * seek in it, and `stream` plays it as it arrives. A video that is not live is buffered by
     * default. A live upload cannot be buffered.
     */
    videoMode?: VideoMode;
}

/**
 * Keeps the recording and its predictions in a dataset. It records for 3600 seconds unless
 * `mediaCacheSeconds` says otherwise, which then must be at least 600.
 *
 * The dataset that keeps a source's recording and predictions.
 */
export interface Dataset {
    /**
     * Attaches the predictions to the recording as its annotation. True by default.
     */
    annotate?: boolean;
    /**
     * Labels the annotation `pop:<popName>`. At most 128 bytes: a letter or digit first, then
     * letters, digits, `.`, `_`, `+` and `-`. A short hash of the Pop by default.
     */
    popName?: string;
    /**
     * Your own stable id for the camera or stream, to group its runs. At most 255 characters,
     * no control characters.
     */
    streamId?: string;
    /**
     * The stream's name. At most 255 characters, no control characters, and only with
     * `streamId`.
     */
    streamName?: string;
    /**
     * The dataset's UUID.
     */
    uuid: string;
}

export type SetSourceEvent = "prediction.made" | "prediction.tracked" | "prediction.selected";

export type GroupMember = GroupMemberURL | GroupMemberUpload;

export interface GroupMemberURL {
    url: string;
}

export interface GroupMemberUpload {
    upload: GroupMemberUploadUpload;
}

export interface GroupMemberUploadUpload {
    bytes?:      number;
    contentType: string;
}

export type SetSourceMode = "queue" | "preempt";

/**
 * Where a source's results go, besides to you.
 */
export interface Output {
    /**
     * Sends several events in one request.
     */
    batch?: OutputBatch;
    /**
     * False turns the output off. True by default.
     */
    enabled?: boolean;
    /**
     * What the output takes. `stream.status_changed` is the source's start and end. All but
     * `prediction.tracked` by default. Name only one of `prediction.made` and
     * `prediction.tracked`.
     */
    events?: OutputEvent[];
    /**
     * How much of each event is sent. `full` by default.
     */
    format?: OutputFormat;
    /**
     * Names the output in warnings. Each output of a source needs its own.
     */
    name: string;
    /**
     * How many events wait for delivery before the oldest is dropped. 0 or left out means 1000.
     */
    queue?: number;
    /**
     * How a failed delivery is tried again.
     */
    retry?: OutputRetry;
    type:   OutputType;
    /**
     * Where the events are sent.
     */
    webhook: Webhook;
}

/**
 * Sends several events in one request.
 *
 * Sends events as JSON arrays instead of one for each request.
 */
export interface OutputBatch {
    /**
     * The longest an event waits for its batch to fill, such as `'5s'`. 1 second by default, 1
     * minute at most.
     */
    maxDelay?: string;
    /**
     * The most events in one request.
     */
    maxEvents: number;
}

export type OutputEvent = "prediction.made" | "prediction.tracked" | "prediction.selected" | "stream.status_changed";

/**
 * How much of each event is sent. `full` by default.
 */
export type OutputFormat = "full" | "envelopeOnly" | "contentOnly";

/**
 * How a failed delivery is tried again.
 *
 * How a delivery that fails is tried again.
 */
export interface OutputRetry {
    /**
     * How long after the first try an event is dropped. 10 minutes by default, 1 hour at most.
     */
    giveUpAfter?: string;
    /**
     * The first wait before trying again, such as `'1s'`, which is the default.
     */
    initialBackoff?: string;
    /**
     * The longest wait between tries. 60 seconds by default, and not less than `initialBackoff`.
     */
    maxBackoff?: string;
}

export type OutputType = "webhook";

/**
 * Where the events are sent.
 *
 * Where a webhook output sends its events.
 */
export interface Webhook {
    /**
     * Headers sent with each request, such as `Authorization`.
     */
    headers?: { [key: string]: string };
    /**
     * How long one request may take, such as `'10s'`.
     */
    timeout?: string;
    /**
     * The `http` or `https` address that events are sent to.
     */
    url: string;
}

/**
 * Parameters for one inference component, set for one source.
 */
export interface ComponentParams {
    /**
     * The id of the inference component the values are for.
     */
    componentId: number;
    /**
     * The parameter values, as a JSON object.
     */
    values: { [key: string]: unknown };
}

/**
 * How much of the frames a recording keeps where EyePop encodes it, as with
 * `mediaCacheReencode` or `recordMotionOnly`: `standard` to watch back what happened,
 * `high` for small or faint detail, such as a dataset to train on, `highest` for the
 * faintest. `standard` by default.
 */
export type RecordingQuality = "standard" | "high" | "highest";

/**
 * Scales the video or image down to fit inside this box before inference.
 *
 * A box that frames are scaled down to fit inside. The aspect ratio is kept, nothing is
 * scaled up, and a scaled frame has square pixels and even sides.
 */
export interface TargetResolution {
    /**
     * Height of the box in pixels.
     */
    height: number;
    /**
     * Width of the box in pixels.
     */
    width: number;
}

export interface SetSourceUpload {
    contentType: string;
}

/**
 * For an upload only: `buffer` takes in the whole video before it plays, so that it can
 * seek in it, and `stream` plays it as it arrives. A video that is not live is buffered by
 * default. A live upload cannot be buffered.
 */
export type VideoMode = "buffer" | "stream";

/**
 * Says the bytes of the current chunked upload, or of one group member, are complete.
 */
export interface Uploaded {
    id:      string;
    member?: number;
    type:    "uploaded";
}

/**
 * Stops a source, which then ends with `end` reason `stopped`.
 */
export interface StopSource {
    id:   string;
    type: "stopSource";
}

/**
 * Asks for the graph of the running pipeline. Answered with `result`.
 */
export interface GetGraph {
    format:   GetGraphFormat;
    id:       string;
    type:     "getGraph";
    verbose?: boolean;
}

export type GetGraphFormat = "dot" | "png" | "pdf";

/**
 * Asks the server to close the socket.
 */
export interface Quit {
    id:   string;
    type: "quit";
}

/**
 * The answer to a command. Its other members depend on the command.
 *
 * A chunked upload may send its bytes, up to `credit`.
 *
 * A chunked upload may send `bytes` more. Never dropped.
 *
 * The pipeline began to play the source.
 *
 * A prediction for one processed frame of the source.
 *
 * Live sources only: the pipeline dropped predictions because the client read too slowly.
 *
 * The compute the source's remote calls used so far. Each message carries the total so
 * far.
 *
 * What a source waits for, such as a model that is still starting. Sent when it changes.
 *
 * Something about a source that does not stop it, such as an output that drops events or a
 * livestream that loses frames.
 *
 * The source ended.
 */
export type Message = CommandResult | Send | Credit | StartMessage | PredictionMessage | DroppedMessage | UsageMessage | StatusMessage | WarningMessage | EndMessage | Done | Pong | ErrorMessage;

/**
 * The answer to a command. Its other members depend on the command.
 */
export interface CommandResult {
    id:   string;
    type: "result";
    [property: string]: unknown;
}

/**
 * A chunked upload may send its bytes, up to `credit`.
 */
export interface Send {
    credit?: number;
    id:      string;
    member?: number;
    type:    "send";
    [property: string]: unknown;
}

/**
 * A chunked upload may send `bytes` more. Never dropped.
 */
export interface Credit {
    bytes?:  number;
    id:      string;
    member?: number;
    type:    "credit";
    [property: string]: unknown;
}

/**
 * The pipeline began to play the source.
 */
export interface StartMessage {
    /**
     * The id of the source the message belongs to.
     */
    id: string;
    /**
     * On a source that records to the media cache: the id that reads the recording back.
     */
    mediaId?: string;
    type:     "start";
    [property: string]: unknown;
}

/**
 * A prediction for one processed frame of the source.
 */
export interface PredictionMessage {
    /**
     * The id of the source the message belongs to.
     */
    id:         string;
    prediction: Prediction;
    type:       "prediction";
    [property: string]: unknown;
}

/**
 * One processed frame, prediction format v4. Every member is optional and unknown members
 * are kept. The raw output, features and embeddings are not typed: they stay in the
 * original JSON.
 */
export interface Prediction {
    /**
     * When the media was captured, as the pipeline reports it. Present only when the source
     * gives it.
     */
    captured_at?: number;
    /**
     * Labels for the frame as a whole.
     */
    classes?: PredictedClass[];
    /**
     * Compute units the frame's remote calls used, in whole units. Absent when they used none.
     */
    compute_units?: number;
    /**
     * The frame-level depth map.
     */
    depth?: Depth;
    /**
     * Further results of the abilities, as raw JSON objects. The SDK does not type them.
     */
    details?: { [key: string]: unknown }[];
    /**
     * The length of media this prediction covers, as the pipeline reports it.
     */
    duration?: number;
    /**
     * Groups of key points found in the frame.
     */
    keyPoints?: PredictedKeyPoints[];
    /**
     * Meshes found in the frame.
     */
    meshes?: PredictedMesh[];
    /**
     * The same in milli compute units.
     */
    milli_compute_units?: number;
    /**
     * The motion the frame belongs to, on a source with motion detection.
     */
    motions?: Motion[];
    /**
     * The objects found in the frame.
     */
    objects?: PredictedObject[];
    /**
     * A media-specific offset. For video, the frame number.
     */
    offset?: number;
    /**
     * The timestamp in seconds.
     */
    seconds?: number;
    /**
     * True on a selected prediction. It describes an earlier frame and arrives after later
     * ones, so skip it when counting frames. The track id of its selected object links it to
     * the predictions of that track.
     */
    selected?: boolean;
    /**
     * Height in pixels of the coordinate system of every coordinate in this prediction: the
     * source frame.
     */
    source_height?: number;
    /**
     * Identifies the source media, as the pipeline reports it.
     */
    source_id?: string;
    /**
     * Width in pixels of the coordinate system of every coordinate in this prediction: the
     * source frame.
     */
    source_width?: number;
    /**
     * Text found in the frame.
     */
    texts?: PredictedText[];
    /**
     * When the frame occurs, in nanoseconds from the start of the media.
     */
    timestamp?: number;
    /**
     * Model token sequences found in the frame.
     */
    tokens?: PredictedTokens[];
    /**
     * Tracks that started or ended at this frame.
     */
    track_events?: TrackEvent[];
    [property: string]: unknown;
}

/**
 * A label with a confidence.
 */
export interface PredictedClass {
    /**
     * The category of the label.
     */
    category?: string;
    /**
     * The label.
     */
    classLabel?: string;
    /**
     * The model's confidence.
     */
    confidence?: number;
    [property: string]: unknown;
}

/**
 * The frame-level depth map.
 *
 * A frame-level depth map. The values and the world coordinates are base64 text. Semantic
 * is an open string, so a value a newer pipeline adds is kept.
 */
export interface Depth {
    /**
     * Height of the map, in pixels.
     */
    height?: number;
    /**
     * What the values mean. An open string.
     */
    semantic?: string;
    /**
     * The map's values, as base64 text.
     */
    values?: string;
    /**
     * Width of the map, in pixels.
     */
    width?: number;
    /**
     * World coordinates of the map's pixels, as base64 text. Present when the pop's depth map
     * sets to-world.
     */
    world?: string;
    [property: string]: unknown;
}

/**
 * A group of key points, such as the joints of one body.
 */
export interface PredictedKeyPoints {
    /**
     * The category of the group.
     */
    category?: string;
    /**
     * The model's confidence for the group.
     */
    confidence?: number;
    /**
     * The key points, with coordinates in source pixels.
     */
    points?: PredictedKeyPoint[];
    [property: string]: unknown;
}

/**
 * One key point. Its coordinates are in source pixels, with the origin at the top left of
 * the frame.
 *
 * A point in source pixels, with the origin at the top left of the frame. Z is
 * model-relative depth; the world coordinates are in metres and absent for a point the
 * pipeline could not place.
 */
export interface PredictedKeyPoint {
    /**
     * The category of the key point.
     */
    category?: string;
    /**
     * The key point's name.
     */
    classLabel?: string;
    /**
     * The model's confidence.
     */
    confidence?: number;
    /**
     * Whether the key point is visible.
     */
    visible?: boolean;
    /**
     * X in metres. Absent for a point the pipeline could not place.
     */
    worldX?: number;
    /**
     * Y in metres. Absent for a point the pipeline could not place.
     */
    worldY?: number;
    /**
     * Z in metres. Absent for a point the pipeline could not place.
     */
    worldZ?: number;
    /**
     * Distance from the left edge of the frame, in source pixels.
     */
    x?: number;
    /**
     * Distance from the top edge of the frame, in source pixels.
     */
    y?: number;
    /**
     * Model-relative depth.
     */
    z?: number;
    [property: string]: unknown;
}

/**
 * A mesh of points. Its coordinates are in source pixels, with the origin at the top left
 * of the frame.
 */
export interface PredictedMesh {
    /**
     * The category of the mesh.
     */
    category?: string;
    /**
     * The model's confidence for the mesh.
     */
    confidence?: number;
    /**
     * The mesh's points.
     */
    points?: Point[];
    [property: string]: unknown;
}

/**
 * A point in source pixels, with the origin at the top left of the frame. Z is
 * model-relative depth; the world coordinates are in metres and absent for a point the
 * pipeline could not place.
 */
export interface Point {
    /**
     * X in metres. Absent for a point the pipeline could not place.
     */
    worldX?: number;
    /**
     * Y in metres. Absent for a point the pipeline could not place.
     */
    worldY?: number;
    /**
     * Z in metres. Absent for a point the pipeline could not place.
     */
    worldZ?: number;
    /**
     * Distance from the left edge of the frame, in source pixels.
     */
    x?: number;
    /**
     * Distance from the top edge of the frame, in source pixels.
     */
    y?: number;
    /**
     * Model-relative depth.
     */
    z?: number;
    [property: string]: unknown;
}

/**
 * A stretch of motion in the media.
 */
export interface Motion {
    /**
     * When the motion began, in nanoseconds from the start of the media.
     */
    begin_timestamp?: number;
    /**
     * When the motion was over, in nanoseconds from the start of the media. Absent while it
     * lasts.
     */
    finished_timestamp?: number;
    [property: string]: unknown;
}

/**
 * An object found in a frame. Its box is in source pixels, with the origin at the top left
 * of the frame. Results for the object nest inside it.
 */
export interface PredictedObject {
    /**
     * The category of the result.
     */
    category?: string;
    /**
     * Further labels for the object.
     */
    classes?: PredictedClass[];
    /**
     * The object's class, such as person.
     */
    classLabel?: string;
    /**
     * The model's confidence.
     */
    confidence?: number;
    /**
     * The object's contours, in source pixels.
     */
    contours?: Contour[];
    /**
     * Further results of the abilities, as raw JSON objects. The SDK does not type them.
     */
    details?: { [key: string]: unknown }[];
    /**
     * The pipeline's global id for the object, when it assigns one.
     */
    globalObjectId?: number;
    /**
     * Height of the bounding box, in source pixels.
     */
    height?: number;
    /**
     * Groups of key points found on the object.
     */
    keyPoints?: PredictedKeyPoints[];
    /**
     * The object's segmentation mask.
     */
    mask?: Mask;
    /**
     * Meshes found on the object.
     */
    meshes?: PredictedMesh[];
    /**
     * Objects found inside this object.
     */
    objects?: PredictedObject[];
    /**
     * The object's orientation, as the pipeline reports it.
     */
    orientation?: number;
    /**
     * The object's outline, as points in source pixels.
     */
    outline?: Point[];
    /**
     * Text found in the object.
     */
    texts?: PredictedText[];
    /**
     * The track the object belongs to, when the pipeline tracks it. It stays the same across
     * frames.
     */
    trackId?: number;
    /**
     * Width of the bounding box, in source pixels.
     */
    width?: number;
    /**
     * Left edge of the bounding box, in source pixels.
     */
    x?: number;
    /**
     * Top edge of the bounding box, in source pixels.
     */
    y?: number;
    [property: string]: unknown;
}

/**
 * A closed outline of points in source pixels, with optional holes.
 */
export interface Contour {
    /**
     * Inner rings cut out of the contour, each a list of points.
     */
    cutouts?: Array<Point[]>;
    /**
     * The points of the outer ring, in order.
     */
    points?: Point[];
    [property: string]: unknown;
}

/**
 * The object's segmentation mask.
 *
 * The bitmap and the world coordinates are base64 text.
 */
export interface Mask {
    /**
     * The bitmap, as base64 text.
     */
    bitmap?: string;
    /**
     * Height of the bitmap, in pixels.
     */
    height?: number;
    /**
     * Bytes per row of the bitmap.
     */
    stride?: number;
    /**
     * Width of the bitmap, in pixels.
     */
    width?: number;
    /**
     * World coordinates of the mask pixels, as base64 text.
     */
    world?: string;
    [property: string]: unknown;
}

/**
 * Text read from a frame or an object.
 */
export interface PredictedText {
    /**
     * The category of the text.
     */
    category?: string;
    /**
     * The model's confidence.
     */
    confidence?: number;
    /**
     * The text.
     */
    text?: string;
    [property: string]: unknown;
}

/**
 * A sequence of model tokens. The SDK does not decode them.
 */
export interface PredictedTokens {
    /**
     * The category of the tokens.
     */
    category?: string;
    /**
     * The model's confidence.
     */
    confidence?: number;
    /**
     * The token ids as the server reports them, raw and not decoded by the SDK.
     */
    tokens?: number[];
    [property: string]: unknown;
}

/**
 * A track that started or ended at a frame.
 */
export interface TrackEvent {
    /**
     * When the track ended, in nanoseconds. Absent when not known.
     */
    ended_at?: number;
    /**
     * True when the track ended.
     */
    is_ended?: boolean;
    /**
     * When the track started, in nanoseconds. Absent when not known.
     */
    started_at?: number;
    /**
     * The track's id, as the track id of its objects.
     */
    track_id?: number;
    [property: string]: unknown;
}

/**
 * Live sources only: the pipeline dropped predictions because the client read too slowly.
 */
export interface DroppedMessage {
    /**
     * The number of predictions dropped.
     */
    count?: number;
    /**
     * The id of the source the message belongs to.
     */
    id:   string;
    type: "dropped";
    [property: string]: unknown;
}

/**
 * The compute the source's remote calls used so far. Each message carries the total so far.
 */
export interface UsageMessage {
    /**
     * The id of the source the message belongs to.
     */
    id: string;
    /**
     * Milli compute units used so far.
     */
    milliComputeUnits?: number;
    type:               "usage";
    [property: string]: unknown;
}

/**
 * What a source waits for, such as a model that is still starting. Sent when it changes.
 */
export interface StatusMessage {
    /**
     * The ability that waits, when one does.
     */
    ability?: string;
    /**
     * The id of the source the message belongs to.
     */
    id: string;
    /**
     * The same, in words for people.
     */
    message?: string;
    /**
     * What the source waits for: queued, scaling, warming or processing for a VLM ability. New
     * states may come.
     */
    state: string;
    type:  "status";
    [property: string]: unknown;
}

/**
 * Something about a source that does not stop it, such as an output that drops events or a
 * livestream that loses frames.
 */
export interface WarningMessage {
    /**
     * The id of the source the message belongs to.
     */
    id: string;
    /**
     * What the warning is about, such as its code and what was measured.
     */
    info?: { [key: string]: unknown };
    /**
     * The warning, in words for people.
     */
    message?: string;
    type:     "warning";
    [property: string]: unknown;
}

/**
 * The source ended.
 */
export interface EndMessage {
    /**
     * Frames the pipeline dropped of a live source to keep up, 0 included. Absent for a source
     * that is not live.
     */
    droppedFrames?: number;
    /**
     * The id of the source the message belongs to.
     */
    id: string;
    /**
     * Text for the reason, when the pipeline gives one.
     */
    message?: string;
    /**
     * Milli compute units the source's remote calls used in all. Absent when none.
     */
    milliComputeUnits?: number;
    /**
     * Why the source ended.
     */
    reason: EndMessageReason;
    type:   "end";
    [property: string]: unknown;
}

/**
 * Why the source ended.
 */
export type EndMessageReason = "eos" | "error" | "preempted" | "stopped";

export interface Done {
    type: "done";
    [property: string]: unknown;
}

export interface Pong {
    id:   string;
    type: "pong";
    [property: string]: unknown;
}

export interface ErrorMessage {
    error:    string;
    id?:      string;
    message?: string;
    type:     "error";
    [property: string]: unknown;
}

/**
 * One answer of a run, in the same shape for every source.
 */
export interface RunResult {
    /**
     * The compute units used. For a video or a livestream, the total EyePop has reported so
     * far, which can lag behind: the first results may show 0, and `end` gives the total EyePop
     * reported for the run.
     */
    computeUnits: number;
    /**
     * Why an item of a list failed. Only in a list, on an item that failed.
     */
    error?: unknown;
    /**
     * The recording the predictions belong to. Only from a source that records. A livestream
     * that reconnects starts a new recording, with a new id.
     */
    mediaId?:    string;
    predictions: Prediction[];
    /**
     * What was passed in: a photo, a group or `media`, alone or with its options.
     */
    source: unknown;
}

/**
 * What a run waits for, or a warning about it.
 */
export interface RunStatus {
    /**
     * The ability that waits, when one does.
     */
    ability?: string;
    /**
     * For `dropped`: how many predictions EyePop left out.
     */
    count?: number;
    /**
     * For `retrying`: why the last try failed.
     */
    error?: unknown;
    /**
     * For `warning`: what the warning is about, as EyePop sent it, such as its code and what
     * was measured.
     */
    info?: { [key: string]: unknown };
    /**
     * For `recording`: the id that reads the recording back.
     */
    mediaId?: string;
    /**
     * EyePop's words for the state, when it sent some.
     */
    message?: string;
    /**
     * For `retrying`: how long the SDK waits before the next try.
     */
    retryInMs?: number;
    /**
     * One of the known states of `statusState`, or one that EyePop adds later.
     */
    state: string;
}

/**
 * How a run ended.
 */
export interface RunEnd {
    /**
     * The compute units EyePop reported for the run, or so far after `stop()`. A dropped
     * connection can leave out its last few seconds.
     */
    computeUnits: number;
    /**
     * For a livestream: the frames EyePop skipped to keep up, as far as it reported them, over
     * every reconnect. Absent when it reported none.
     */
    droppedFrames?: number;
    /**
     * `eos` when the run reached its end.
     */
    reason: RunEndReason;
}

/**
 * `eos` when the run reached its end.
 */
export type RunEndReason = "eos" | "stopped" | "preempted";

/**
 * Settings for one run or pipeline. Whatever is left out comes from the environment, then
 * from the defaults.
 */
export interface Config {
    /**
     * The account to use, when the key can use several. Defaults to `EYEPOP_ACCOUNT_UUID`.
     */
    accountUuid?: string;
    /**
     * Defaults to `EYEPOP_API_KEY`.
     */
    apiKey?: string;
    /**
     * Defaults to `EYEPOP_AUTH_URL`, then to the one that matches `pipelineUrl`.
     */
    authUrl?: string;
    /**
     * Any EyePop JWT, such as a login's. Used instead of the API key.
     */
    jwt?: string;
    /**
     * Defaults to `EYEPOP_URL`, then to production.
     */
    pipelineUrl?: string;
    /**
     * How long the SDK keeps trying a photo or the start of a video before it gives the last
     * error. 15 minutes by default. A livestream keeps trying until it is stopped. One try
     * takes at most 3 minutes, or `timeoutMs` if that is shorter, not counting the time a photo
     * of a list waits in line or a video file uploads.
     */
    timeoutMs?: number;
}

/**
 * The codes a program can act on. The server may add others, so `EyePopError.code` takes
 * any string too.
 */
export type ErrorCode = "missing_api_key" | "unauthorized" | "forbidden" | "account_required" | "rate_limited" | "connection_failed" | "timed_out" | "unexpected_answer" | "stopped" | "pipeline_closed" | "path_unsupported" | "file_unreadable" | "invalid_request" | "invalid_pop" | "unsupported_pop" | "ability_unavailable" | "origin_not_allowed" | "no_caller" | "too_large" | "unsupported_media_type" | "not_a_single_image" | "source_failed" | "source_timeout" | "upload_stalled" | "asset_not_found" | "asset_not_ready" | "asset_unsupported" | "asset_unavailable" | "dataset_refused" | "dataset_unavailable" | "invalid_media_id" | "no_account" | "stream_not_found" | "media_expired" | "media_gap" | "media_not_yet_available" | "invalid_bbox" | "clip_too_long" | "media_cache_unreachable" | "media_cache_not_configured" | "extraction_failed" | "segment_busy" | "disk_full" | "dataset_recording_not_found" | "dataset_not_configured" | "live_source_open" | "queue_full" | "overloaded" | "shutting_down" | "pipeline_start_failed" | "pipeline_stopped" | "internal_error";

/**
 * The known states of a run. `retrying`: a try failed, and the SDK tries again.
 * `recording`: a source that records started, with the `mediaId` of its recording.
 * `warning`: EyePop tells of something that does not stop the run. `dropped`: EyePop left
 * out predictions of a livestream that was read too slowly. `queued`, `scaling`, `warming`
 * and `processing`: an ability waits for its model. EyePop may add states, so the SDK's
 * `Status.state` takes any string too.
 */
export type StatusState = "retrying" | "recording" | "dropped" | "warning" | "queued" | "scaling" | "warming" | "processing";

/**
 * How the upload of a recording to its dataset is doing.
 */
export interface DatasetStatus {
    /**
     * Whether the predictions are attached to the recording as its annotation.
     */
    annotate: boolean;
    /**
     * The assets the recording has made in the dataset.
     */
    assets: number;
    /**
     * The bytes uploaded.
     */
    bytesUploaded: number;
    chunks:        DatasetChunks;
    /**
     * The timestamp in nanoseconds up to which predictions are written. `null` before any are.
     */
    coveredNs: number | null;
    /**
     * Whose token uploads the recording: `caller` for your own, `uploader` for EyePop's.
     */
    credential: string;
    /**
     * The UUID of the dataset that keeps the recording.
     */
    datasetUuid: string;
    /**
     * How many chunks were dropped, by reason, such as `media_expired` or `dataset_refused`.
     * Empty when none were.
     */
    drops: { [key: string]: number };
    /**
     * When the source ended, as an ISO 8601 time. `null` while it runs.
     */
    endedAt: null | string;
    /**
     * When the recording was last seen running, as an ISO 8601 time. Refreshed every few
     * minutes.
     */
    lastSeenAt: string;
    /**
     * Stretches of the recording that are uploaded without their predictions, because those
     * were lost.
     */
    lostFlushes: number;
    /**
     * The recording's id.
     */
    mediaId: string;
    /**
     * The annotation's label is `pop:<popName>`. A short hash of the Pop when the source gave
     * no name.
     */
    popName: string;
    /**
     * When the source started, as an ISO 8601 time.
     */
    startedAt: string;
    /**
     * The source's `streamId`, when it gave one.
     */
    streamId?: string;
    /**
     * The source's `streamName`, when it gave one.
     */
    streamName?: string;
    [property: string]: unknown;
}

/**
 * The recording's chunks by state. The newest chunks of a running recording are not counted
 * yet.
 */
export interface DatasetChunks {
    /**
     * Uploaded.
     */
    done: number;
    /**
     * Given up on. `drops` says why.
     */
    dropped: number;
    /**
     * Waiting to be uploaded, or to be tried again.
     */
    pending: number;
    [property: string]: unknown;
}
