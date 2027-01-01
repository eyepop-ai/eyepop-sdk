
from enum import Enum
from dataclasses import dataclass
from typing import Any, cast, TypeVar, Type, Callable


T = TypeVar("T")
EnumT = TypeVar("EnumT", bound=Enum)


def from_float(x: Any) -> float:
    assert isinstance(x, (float, int)) and not isinstance(x, bool)
    return float(x)


def from_none(x: Any) -> Any:
    assert x is None
    return x


def from_union(fs, x):
    for f in fs:
        try:
            return f(x)
        except:
            pass
    assert False


def from_int(x: Any) -> int:
    assert isinstance(x, int) and not isinstance(x, bool)
    return x


def to_float(x: Any) -> float:
    assert isinstance(x, (int, float))
    return x


def from_str(x: Any) -> str:
    assert isinstance(x, str)
    return x


def to_enum(c: Type[EnumT], x: Any) -> EnumT:
    assert isinstance(x, c)
    return x.value


def from_list(f: Callable[[Any], T], x: Any) -> list[T]:
    assert isinstance(x, list)
    return [f(y) for y in x]


def to_class(c: Type[T], x: Any) -> dict:
    assert isinstance(x, c)
    return cast(Any, x).to_dict()


def from_bool(x: Any) -> bool:
    assert isinstance(x, bool)
    return x


def from_tagged_union(tag, fs, x):
    assert isinstance(x, dict)
    return fs[x[tag]](x)


def from_dict(f: Callable[[Any], T], x: Any) -> dict[str, T]:
    assert isinstance(x, dict)
    return { k: f(v) for (k, v) in x.items() }


class ComponentFinderComponentType(Enum):
    componentfinder = "component_finder"


class ContourType(Enum):
    """The shape to fit. The default is `polygon`."""

    allpixels = "all_pixels"
    polygon = "polygon"
    convexhull = "convex_hull"
    houghcircles = "hough_circles"
    circle = "circle"
    triangle = "triangle"
    rectangle = "rectangle"


class ContourFinderComponentType(Enum):
    contourfinder = "contour_finder"


class ForwardComponentType(Enum):
    forward = "forward"


class MotionModel(Enum):
    """DeepSORT only. How the objects move."""

    randomwalk = "random_walk"
    constantvelocity = "constant_velocity"
    constantacceleration = "constant_acceleration"


class Tracker(Enum):
    """The tracker to use. Each one refuses the settings of the other. Left out, the settings
    decide.
    """
    deepsort = "deepsort"
    botsort = "botsort"


class TrackerMode(Enum):
    """BoT-SORT only. All of its settings for one kind of scene. A setting you give yourself
    wins.
    """
    smallorcrowded = "small_or_crowded"
    largeandsparse = "large_and_sparse"


class TrackingComponentType(Enum):
    tracking = "tracking"


@dataclass
class PopCrop:
    """How to cut objects out of the frame."""

    boxPadding: float | None = None
    """How much to grow each box before the cut."""

    maxItems: int | None = None
    """How many objects of a frame to pass on. The default is 16. Not for `select_crop`."""

    orientationTargetAngle: float | None = None
    """The angle, in degrees, to turn each object to."""

    @staticmethod
    def from_dict(obj: Any) -> 'PopCrop':
        assert isinstance(obj, dict)
        boxPadding = from_union([from_float, from_none], obj.get("boxPadding"))
        maxItems = from_union([from_int, from_none], obj.get("maxItems"))
        orientationTargetAngle = from_union([from_float, from_none], obj.get("orientationTargetAngle"))
        return PopCrop(boxPadding, maxItems, orientationTargetAngle)

    def to_dict(self) -> dict:
        result: dict = {}
        if self.boxPadding is not None:
            result["boxPadding"] = from_union([to_float, from_none], self.boxPadding)
        if self.maxItems is not None:
            result["maxItems"] = from_union([from_int, from_none], self.maxItems)
        if self.orientationTargetAngle is not None:
            result["orientationTargetAngle"] = from_union([to_float, from_none], self.orientationTargetAngle)
        return result


class SelectMode(Enum):
    mostrelevant = "most_relevant"


@dataclass
class PopSelect:
    """How to pick the best frame of each track. `select_crop` and `select_full` need it."""

    intervalSeconds: float | None = None
    """Picks a frame this often while the track lasts, instead of once at its end."""

    minTrackLengthSeconds: float | None = None
    """Tracks shorter than this are never picked."""

    mode: SelectMode | None = None
    relevancyModel: str | None = None
    """The ability that scores each object on every frame, by name. Set at most one of this and
    `relevancyModelUuid`.
    """
    relevancyModelUuid: str | None = None
    """The same ability, by UUID."""

    @staticmethod
    def from_dict(obj: Any) -> 'PopSelect':
        assert isinstance(obj, dict)
        intervalSeconds = from_union([from_float, from_none], obj.get("intervalSeconds"))
        minTrackLengthSeconds = from_union([from_float, from_none], obj.get("minTrackLengthSeconds"))
        mode = from_union([SelectMode, from_none], obj.get("mode"))
        relevancyModel = from_union([from_str, from_none], obj.get("relevancyModel"))
        relevancyModelUuid = from_union([from_str, from_none], obj.get("relevancyModelUuid"))
        return PopSelect(intervalSeconds, minTrackLengthSeconds, mode, relevancyModel, relevancyModelUuid)

    def to_dict(self) -> dict:
        result: dict = {}
        if self.intervalSeconds is not None:
            result["intervalSeconds"] = from_union([to_float, from_none], self.intervalSeconds)
        if self.minTrackLengthSeconds is not None:
            result["minTrackLengthSeconds"] = from_union([to_float, from_none], self.minTrackLengthSeconds)
        if self.mode is not None:
            result["mode"] = from_union([lambda x: to_enum(SelectMode, x), from_none], self.mode)
        if self.relevancyModel is not None:
            result["relevancyModel"] = from_union([from_str, from_none], self.relevancyModel)
        if self.relevancyModelUuid is not None:
            result["relevancyModelUuid"] = from_union([from_str, from_none], self.relevancyModelUuid)
        return result


class OperatorType(Enum):
    """`crop` passes each object, cut out of the frame. `full` passes the whole frame.
    `crop_with_full_fallback` passes the whole frame when there is no object. The two
    `select` kinds pass the best frame of each track, and only a tracking component can use
    them.
    """
    full = "full"
    crop = "crop"
    cropwithfullfallback = "crop_with_full_fallback"
    selectcrop = "select_crop"
    selectfull = "select_full"


@dataclass
class PopForwardOperator:
    """What to pass on to the next components."""

    crop: PopCrop | None = None
    includeClasses: list[str] | None = None
    """Passes on only objects with these class labels."""

    select: PopSelect | None = None
    type: OperatorType | None = None
    """`crop` passes each object, cut out of the frame. `full` passes the whole frame.
    `crop_with_full_fallback` passes the whole frame when there is no object. The two
    `select` kinds pass the best frame of each track, and only a tracking component can use
    them.
    """

    @staticmethod
    def from_dict(obj: Any) -> 'PopForwardOperator':
        assert isinstance(obj, dict)
        crop = from_union([PopCrop.from_dict, from_none], obj.get("crop"))
        includeClasses = from_union([lambda x: from_list(from_str, x), from_none], obj.get("includeClasses"))
        select = from_union([PopSelect.from_dict, from_none], obj.get("select"))
        type = from_union([OperatorType, from_none], obj.get("type"))
        return PopForwardOperator(crop, includeClasses, select, type)

    def to_dict(self) -> dict:
        result: dict = {}
        if self.crop is not None:
            result["crop"] = from_union([lambda x: to_class(PopCrop, x), from_none], self.crop)
        if self.includeClasses is not None:
            result["includeClasses"] = from_union([lambda x: from_list(from_str, x), from_none], self.includeClasses)
        if self.select is not None:
            result["select"] = from_union([lambda x: to_class(PopSelect, x), from_none], self.select)
        if self.type is not None:
            result["type"] = from_union([lambda x: to_enum(OperatorType, x), from_none], self.type)
        return result


class InferenceType(Enum):
    imageclassification = "image_classification"
    objectdetection = "object_detection"
    keypoints = "key_points"
    ocr = "ocr"
    mesh = "mesh"
    featurevector = "feature_vector"
    semanticsegmentation = "semantic_segmentation"
    segmentation = "segmentation"
    raw = "raw"


class InferenceComponentType(Enum):
    inference = "inference"


@dataclass
class ComponentFinderComponent:
    """A component that splits segmentation masks into the separate objects in them."""

    type: ComponentFinderComponentType
    componentClassLabel: str | None = None
    """The class label for each object found. The default is the label of the object it came
    from.
    """
    dilate: float | None = None
    """How much to grow the mask before the split, from 0 to 1."""

    erode: float | None = None
    """How much to shrink the mask before the split, from 0 to 1."""

    forward: 'PopForward | None' = None
    id: int | None = None
    """The component's id, unique within the pop. The pipeline numbers the components that leave
    it out.
    """
    keepSource: bool | None = None
    """When true, the original mask stays in the result."""

    @staticmethod
    def from_dict(obj: Any) -> 'ComponentFinderComponent':
        assert isinstance(obj, dict)
        type = ComponentFinderComponentType(obj["type"])
        componentClassLabel = from_union([from_str, from_none], obj.get("componentClassLabel"))
        dilate = from_union([from_float, from_none], obj.get("dilate"))
        erode = from_union([from_float, from_none], obj.get("erode"))
        forward = from_union([PopForward.from_dict, from_none], obj.get("forward"))
        id = from_union([from_int, from_none], obj.get("id"))
        keepSource = from_union([from_bool, from_none], obj.get("keepSource"))
        return ComponentFinderComponent(type, componentClassLabel, dilate, erode, forward, id, keepSource)

    def to_dict(self) -> dict:
        result: dict = {}
        result["type"] = to_enum(ComponentFinderComponentType, self.type)
        if self.componentClassLabel is not None:
            result["componentClassLabel"] = from_union([from_str, from_none], self.componentClassLabel)
        if self.dilate is not None:
            result["dilate"] = from_union([to_float, from_none], self.dilate)
        if self.erode is not None:
            result["erode"] = from_union([to_float, from_none], self.erode)
        if self.forward is not None:
            result["forward"] = from_union([lambda x: to_class(PopForward, x), from_none], self.forward)
        if self.id is not None:
            result["id"] = from_union([from_int, from_none], self.id)
        if self.keepSource is not None:
            result["keepSource"] = from_union([from_bool, from_none], self.keepSource)
        return result


@dataclass
class ContourFinderComponent:
    """A component that turns segmentation masks into contours."""

    type: ContourFinderComponentType
    areaThreshold: float | None = None
    """Drops contours smaller than this fraction of the source. Only `polygon` and `all_pixels`
    use it.
    """
    contourType: ContourType | None = None
    """The shape to fit. The default is `polygon`."""

    forward: 'PopForward | None' = None
    id: int | None = None
    """The component's id, unique within the pop. The pipeline numbers the components that leave
    it out.
    """

    @staticmethod
    def from_dict(obj: Any) -> 'ContourFinderComponent':
        assert isinstance(obj, dict)
        type = ContourFinderComponentType(obj["type"])
        areaThreshold = from_union([from_float, from_none], obj.get("areaThreshold"))
        contourType = from_union([ContourType, from_none], obj.get("contourType"))
        forward = from_union([PopForward.from_dict, from_none], obj.get("forward"))
        id = from_union([from_int, from_none], obj.get("id"))
        return ContourFinderComponent(type, areaThreshold, contourType, forward, id)

    def to_dict(self) -> dict:
        result: dict = {}
        result["type"] = to_enum(ContourFinderComponentType, self.type)
        if self.areaThreshold is not None:
            result["areaThreshold"] = from_union([to_float, from_none], self.areaThreshold)
        if self.contourType is not None:
            result["contourType"] = from_union([lambda x: to_enum(ContourType, x), from_none], self.contourType)
        if self.forward is not None:
            result["forward"] = from_union([lambda x: to_class(PopForward, x), from_none], self.forward)
        if self.id is not None:
            result["id"] = from_union([from_int, from_none], self.id)
        return result


@dataclass
class ForwardComponent:
    """A component that only passes frames and predictions on, to branch a pop."""

    type: ForwardComponentType
    forward: 'PopForward | None' = None
    id: int | None = None
    """The component's id, unique within the pop. The pipeline numbers the components that leave
    it out.
    """

    @staticmethod
    def from_dict(obj: Any) -> 'ForwardComponent':
        assert isinstance(obj, dict)
        type = ForwardComponentType(obj["type"])
        forward = from_union([PopForward.from_dict, from_none], obj.get("forward"))
        id = from_union([from_int, from_none], obj.get("id"))
        return ForwardComponent(type, forward, id)

    def to_dict(self) -> dict:
        result: dict = {}
        result["type"] = to_enum(ForwardComponentType, self.type)
        if self.forward is not None:
            result["forward"] = from_union([lambda x: to_class(PopForward, x), from_none], self.forward)
        if self.id is not None:
            result["id"] = from_union([from_int, from_none], self.id)
        return result


@dataclass
class TrackingComponent:
    """A component that gives each object a `trackId` that stays the same from frame to frame.
    It goes in the forward of the inference component that finds the objects.
    """
    type: TrackingComponentType
    agnostic: bool | None = None
    """When true, a track can change class."""

    appearanceThreshold: float | None = None
    """BoT-SORT only. Looks count only for a pair that differs by at most this."""

    classBeta: float | None = None
    """DeepSORT only. How much a new class confidence counts against the track's own, from 0 to
    1.
    """
    classGamma: float | None = None
    """DeepSORT only. What a track's class confidence is multiplied by on a frame without its
    object, from 0 to 1.
    """
    classHysteresis: bool | None = None
    """DeepSORT only. When true, a track holds on to its class."""

    classHysteresisAllowedClasses: list[str] | None = None
    """DeepSORT only. The classes a track can hold on to. The default is every class."""

    classHysteresisHighThreshold: float | None = None
    """DeepSORT only. The confidence at which a track takes a class."""

    classHysteresisLowThreshold: float | None = None
    """DeepSORT only. The confidence below which a track lets go of its class."""

    classHysteresisMinHoldFrames: int | None = None
    """DeepSORT only. How many frames a track keeps its class at least."""

    downweightLowConfidenceDetections: bool | None = None
    """DeepSORT only. When true, an uncertain object moves its track less."""

    forward: 'PopForward | None' = None
    fuseFirstAssociate: bool | None = None
    """BoT-SORT only. When true, confidence counts in the first match."""

    id: int | None = None
    """The component's id, unique within the pop. The pipeline numbers the components that leave
    it out.
    """
    iouThreshold: float | None = None
    """DeepSORT only. The smallest overlap that joins an object to a track."""

    matchThreshold: float | None = None
    """BoT-SORT only. The loosest match for a confident object, as 1 minus the overlap."""

    maxAgeSeconds: float | None = None
    """How long a track is kept after its object was last seen."""

    measurementNoiseArea: float | None = None
    """DeepSORT only. Measurement noise of the box's area."""

    measurementNoiseAspectRatio: float | None = None
    """DeepSORT only. Measurement noise of the box's aspect ratio."""

    measurementNoiseCx: float | None = None
    """DeepSORT only. Measurement noise of the box's centre, across."""

    measurementNoiseCy: float | None = None
    """DeepSORT only. Measurement noise of the box's centre, down."""

    motionModel: MotionModel | None = None
    """DeepSORT only. How the objects move."""

    newTrackThreshold: float | None = None
    """BoT-SORT only. The confidence an object needs to start a track."""

    outputUnconfirmed: bool | None = None
    """BoT-SORT only. When true, an object has a `trackId` from the first frame, not the second."""

    predictionHorizonSeconds: float | None = None
    """DeepSORT only. How long a track keeps moving after its object was last seen."""

    processNoiseAcceleration: float | None = None
    """DeepSORT only. Process noise of the acceleration."""

    processNoiseAspectRatio: float | None = None
    """DeepSORT only. Process noise of the box's aspect ratio."""

    processNoisePosition: float | None = None
    """DeepSORT only. Process noise of the box's centre."""

    processNoiseScale: float | None = None
    """DeepSORT only. Process noise of the box's area."""

    processNoiseVelocity: float | None = None
    """DeepSORT only. Process noise of the velocity."""

    proximityThreshold: float | None = None
    """BoT-SORT only. Looks count only for a pair whose 1 minus the overlap is at most this."""

    reidModel: str | None = None
    """The ability that recognises an object by its looks, by name. Set at most one of this and
    `reidModelUuid`.
    """
    reidModelUuid: str | None = None
    """The same ability, by UUID."""

    secondMatchThreshold: float | None = None
    """BoT-SORT only. The loosest match for an uncertain object, as 1 minus the overlap."""

    simThreshold: float | None = None
    """DeepSORT only. The smallest likeness that joins an object to a track."""

    toWorld: bool | None = None
    """When true, this component's points also carry world coordinates. The pop needs a
    `depthMap`.
    """
    tracker: Tracker | None = None
    """The tracker to use. Each one refuses the settings of the other. Left out, the settings
    decide.
    """
    trackerMode: TrackerMode | None = None
    """BoT-SORT only. All of its settings for one kind of scene. A setting you give yourself
    wins.
    """
    trackHighThreshold: float | None = None
    """BoT-SORT only. Objects above this confidence are matched first."""

    trackLowThreshold: float | None = None
    """BoT-SORT only. Objects at or below this confidence are ignored."""

    unconfirmedEmbeddingScale: float | None = None
    """BoT-SORT only. How much looks count when a track is confirmed. More than 0."""

    unconfirmedMatchThreshold: float | None = None
    """BoT-SORT only. The loosest match that confirms a track seen on one frame."""

    useEmbeddings: bool | None = None
    """BoT-SORT only. When true, looks count in a match. Needs `reidModel` or `reidModelUuid`."""

    @staticmethod
    def from_dict(obj: Any) -> 'TrackingComponent':
        assert isinstance(obj, dict)
        type = TrackingComponentType(obj["type"])
        agnostic = from_union([from_bool, from_none], obj.get("agnostic"))
        appearanceThreshold = from_union([from_float, from_none], obj.get("appearanceThreshold"))
        classBeta = from_union([from_float, from_none], obj.get("classBeta"))
        classGamma = from_union([from_float, from_none], obj.get("classGamma"))
        classHysteresis = from_union([from_bool, from_none], obj.get("classHysteresis"))
        classHysteresisAllowedClasses = from_union([lambda x: from_list(from_str, x), from_none], obj.get("classHysteresisAllowedClasses"))
        classHysteresisHighThreshold = from_union([from_float, from_none], obj.get("classHysteresisHighThreshold"))
        classHysteresisLowThreshold = from_union([from_float, from_none], obj.get("classHysteresisLowThreshold"))
        classHysteresisMinHoldFrames = from_union([from_int, from_none], obj.get("classHysteresisMinHoldFrames"))
        downweightLowConfidenceDetections = from_union([from_bool, from_none], obj.get("downweightLowConfidenceDetections"))
        forward = from_union([PopForward.from_dict, from_none], obj.get("forward"))
        fuseFirstAssociate = from_union([from_bool, from_none], obj.get("fuseFirstAssociate"))
        id = from_union([from_int, from_none], obj.get("id"))
        iouThreshold = from_union([from_float, from_none], obj.get("iouThreshold"))
        matchThreshold = from_union([from_float, from_none], obj.get("matchThreshold"))
        maxAgeSeconds = from_union([from_float, from_none], obj.get("maxAgeSeconds"))
        measurementNoiseArea = from_union([from_float, from_none], obj.get("measurementNoiseArea"))
        measurementNoiseAspectRatio = from_union([from_float, from_none], obj.get("measurementNoiseAspectRatio"))
        measurementNoiseCx = from_union([from_float, from_none], obj.get("measurementNoiseCx"))
        measurementNoiseCy = from_union([from_float, from_none], obj.get("measurementNoiseCy"))
        motionModel = from_union([MotionModel, from_none], obj.get("motionModel"))
        newTrackThreshold = from_union([from_float, from_none], obj.get("newTrackThreshold"))
        outputUnconfirmed = from_union([from_bool, from_none], obj.get("outputUnconfirmed"))
        predictionHorizonSeconds = from_union([from_float, from_none], obj.get("predictionHorizonSeconds"))
        processNoiseAcceleration = from_union([from_float, from_none], obj.get("processNoiseAcceleration"))
        processNoiseAspectRatio = from_union([from_float, from_none], obj.get("processNoiseAspectRatio"))
        processNoisePosition = from_union([from_float, from_none], obj.get("processNoisePosition"))
        processNoiseScale = from_union([from_float, from_none], obj.get("processNoiseScale"))
        processNoiseVelocity = from_union([from_float, from_none], obj.get("processNoiseVelocity"))
        proximityThreshold = from_union([from_float, from_none], obj.get("proximityThreshold"))
        reidModel = from_union([from_str, from_none], obj.get("reidModel"))
        reidModelUuid = from_union([from_str, from_none], obj.get("reidModelUuid"))
        secondMatchThreshold = from_union([from_float, from_none], obj.get("secondMatchThreshold"))
        simThreshold = from_union([from_float, from_none], obj.get("simThreshold"))
        toWorld = from_union([from_bool, from_none], obj.get("toWorld"))
        tracker = from_union([Tracker, from_none], obj.get("tracker"))
        trackerMode = from_union([TrackerMode, from_none], obj.get("trackerMode"))
        trackHighThreshold = from_union([from_float, from_none], obj.get("trackHighThreshold"))
        trackLowThreshold = from_union([from_float, from_none], obj.get("trackLowThreshold"))
        unconfirmedEmbeddingScale = from_union([from_float, from_none], obj.get("unconfirmedEmbeddingScale"))
        unconfirmedMatchThreshold = from_union([from_float, from_none], obj.get("unconfirmedMatchThreshold"))
        useEmbeddings = from_union([from_bool, from_none], obj.get("useEmbeddings"))
        return TrackingComponent(type, agnostic, appearanceThreshold, classBeta, classGamma, classHysteresis, classHysteresisAllowedClasses, classHysteresisHighThreshold, classHysteresisLowThreshold, classHysteresisMinHoldFrames, downweightLowConfidenceDetections, forward, fuseFirstAssociate, id, iouThreshold, matchThreshold, maxAgeSeconds, measurementNoiseArea, measurementNoiseAspectRatio, measurementNoiseCx, measurementNoiseCy, motionModel, newTrackThreshold, outputUnconfirmed, predictionHorizonSeconds, processNoiseAcceleration, processNoiseAspectRatio, processNoisePosition, processNoiseScale, processNoiseVelocity, proximityThreshold, reidModel, reidModelUuid, secondMatchThreshold, simThreshold, toWorld, tracker, trackerMode, trackHighThreshold, trackLowThreshold, unconfirmedEmbeddingScale, unconfirmedMatchThreshold, useEmbeddings)

    def to_dict(self) -> dict:
        result: dict = {}
        result["type"] = to_enum(TrackingComponentType, self.type)
        if self.agnostic is not None:
            result["agnostic"] = from_union([from_bool, from_none], self.agnostic)
        if self.appearanceThreshold is not None:
            result["appearanceThreshold"] = from_union([to_float, from_none], self.appearanceThreshold)
        if self.classBeta is not None:
            result["classBeta"] = from_union([to_float, from_none], self.classBeta)
        if self.classGamma is not None:
            result["classGamma"] = from_union([to_float, from_none], self.classGamma)
        if self.classHysteresis is not None:
            result["classHysteresis"] = from_union([from_bool, from_none], self.classHysteresis)
        if self.classHysteresisAllowedClasses is not None:
            result["classHysteresisAllowedClasses"] = from_union([lambda x: from_list(from_str, x), from_none], self.classHysteresisAllowedClasses)
        if self.classHysteresisHighThreshold is not None:
            result["classHysteresisHighThreshold"] = from_union([to_float, from_none], self.classHysteresisHighThreshold)
        if self.classHysteresisLowThreshold is not None:
            result["classHysteresisLowThreshold"] = from_union([to_float, from_none], self.classHysteresisLowThreshold)
        if self.classHysteresisMinHoldFrames is not None:
            result["classHysteresisMinHoldFrames"] = from_union([from_int, from_none], self.classHysteresisMinHoldFrames)
        if self.downweightLowConfidenceDetections is not None:
            result["downweightLowConfidenceDetections"] = from_union([from_bool, from_none], self.downweightLowConfidenceDetections)
        if self.forward is not None:
            result["forward"] = from_union([lambda x: to_class(PopForward, x), from_none], self.forward)
        if self.fuseFirstAssociate is not None:
            result["fuseFirstAssociate"] = from_union([from_bool, from_none], self.fuseFirstAssociate)
        if self.id is not None:
            result["id"] = from_union([from_int, from_none], self.id)
        if self.iouThreshold is not None:
            result["iouThreshold"] = from_union([to_float, from_none], self.iouThreshold)
        if self.matchThreshold is not None:
            result["matchThreshold"] = from_union([to_float, from_none], self.matchThreshold)
        if self.maxAgeSeconds is not None:
            result["maxAgeSeconds"] = from_union([to_float, from_none], self.maxAgeSeconds)
        if self.measurementNoiseArea is not None:
            result["measurementNoiseArea"] = from_union([to_float, from_none], self.measurementNoiseArea)
        if self.measurementNoiseAspectRatio is not None:
            result["measurementNoiseAspectRatio"] = from_union([to_float, from_none], self.measurementNoiseAspectRatio)
        if self.measurementNoiseCx is not None:
            result["measurementNoiseCx"] = from_union([to_float, from_none], self.measurementNoiseCx)
        if self.measurementNoiseCy is not None:
            result["measurementNoiseCy"] = from_union([to_float, from_none], self.measurementNoiseCy)
        if self.motionModel is not None:
            result["motionModel"] = from_union([lambda x: to_enum(MotionModel, x), from_none], self.motionModel)
        if self.newTrackThreshold is not None:
            result["newTrackThreshold"] = from_union([to_float, from_none], self.newTrackThreshold)
        if self.outputUnconfirmed is not None:
            result["outputUnconfirmed"] = from_union([from_bool, from_none], self.outputUnconfirmed)
        if self.predictionHorizonSeconds is not None:
            result["predictionHorizonSeconds"] = from_union([to_float, from_none], self.predictionHorizonSeconds)
        if self.processNoiseAcceleration is not None:
            result["processNoiseAcceleration"] = from_union([to_float, from_none], self.processNoiseAcceleration)
        if self.processNoiseAspectRatio is not None:
            result["processNoiseAspectRatio"] = from_union([to_float, from_none], self.processNoiseAspectRatio)
        if self.processNoisePosition is not None:
            result["processNoisePosition"] = from_union([to_float, from_none], self.processNoisePosition)
        if self.processNoiseScale is not None:
            result["processNoiseScale"] = from_union([to_float, from_none], self.processNoiseScale)
        if self.processNoiseVelocity is not None:
            result["processNoiseVelocity"] = from_union([to_float, from_none], self.processNoiseVelocity)
        if self.proximityThreshold is not None:
            result["proximityThreshold"] = from_union([to_float, from_none], self.proximityThreshold)
        if self.reidModel is not None:
            result["reidModel"] = from_union([from_str, from_none], self.reidModel)
        if self.reidModelUuid is not None:
            result["reidModelUuid"] = from_union([from_str, from_none], self.reidModelUuid)
        if self.secondMatchThreshold is not None:
            result["secondMatchThreshold"] = from_union([to_float, from_none], self.secondMatchThreshold)
        if self.simThreshold is not None:
            result["simThreshold"] = from_union([to_float, from_none], self.simThreshold)
        if self.toWorld is not None:
            result["toWorld"] = from_union([from_bool, from_none], self.toWorld)
        if self.tracker is not None:
            result["tracker"] = from_union([lambda x: to_enum(Tracker, x), from_none], self.tracker)
        if self.trackerMode is not None:
            result["trackerMode"] = from_union([lambda x: to_enum(TrackerMode, x), from_none], self.trackerMode)
        if self.trackHighThreshold is not None:
            result["trackHighThreshold"] = from_union([to_float, from_none], self.trackHighThreshold)
        if self.trackLowThreshold is not None:
            result["trackLowThreshold"] = from_union([to_float, from_none], self.trackLowThreshold)
        if self.unconfirmedEmbeddingScale is not None:
            result["unconfirmedEmbeddingScale"] = from_union([to_float, from_none], self.unconfirmedEmbeddingScale)
        if self.unconfirmedMatchThreshold is not None:
            result["unconfirmedMatchThreshold"] = from_union([to_float, from_none], self.unconfirmedMatchThreshold)
        if self.useEmbeddings is not None:
            result["useEmbeddings"] = from_union([from_bool, from_none], self.useEmbeddings)
        return result


@dataclass
class PopForward:
    """What happens next with what a component found."""

    targets: list['InferenceComponent | TrackingComponent | ForwardComponent | ContourFinderComponent | ComponentFinderComponent']
    """The components to run next."""

    operator: PopForwardOperator | None = None

    @staticmethod
    def from_dict(obj: Any) -> 'PopForward':
        assert isinstance(obj, dict)
        targets = from_list(lambda x: from_tagged_union("type", {"inference": InferenceComponent.from_dict, "tracking": TrackingComponent.from_dict, "forward": ForwardComponent.from_dict, "contour_finder": ContourFinderComponent.from_dict, "component_finder": ComponentFinderComponent.from_dict}, x), obj["targets"])
        operator = from_union([PopForwardOperator.from_dict, from_none], obj.get("operator"))
        return PopForward(targets, operator)

    def to_dict(self) -> dict:
        result: dict = {}
        result["targets"] = from_list(lambda x: from_union([lambda x: to_class(InferenceComponent, x), lambda x: to_class(TrackingComponent, x), lambda x: to_class(ForwardComponent, x), lambda x: to_class(ContourFinderComponent, x), lambda x: to_class(ComponentFinderComponent, x)], x), self.targets)
        if self.operator is not None:
            result["operator"] = from_union([lambda x: to_class(PopForwardOperator, x), from_none], self.operator)
        return result


@dataclass
class InferenceComponent:
    """A component that runs an ability. Set exactly one of `ability` and `abilityUuid`."""

    type: InferenceComponentType
    ability: str | None = None
    """The ability's name and version, such as `eyepop.person:latest`."""

    abilityUuid: str | None = None
    """The ability's UUID."""

    categoryName: str | None = None
    """A name put on every prediction of this component, to tell components apart."""

    classes: list[str] | None = None
    """Keeps only predictions with these class labels."""

    confidenceThreshold: float | None = None
    """Drops predictions below this confidence, from 0 to 1."""

    forward: PopForward | None = None
    hidden: bool | None = None
    """When true, the predictions feed the next components but are left out of the result."""

    id: int | None = None
    """The component's id, unique within the pop. Component parameters name it to set values for
    one source.
    """
    inferenceTypes: list[InferenceType] | None = None
    """What to run the ability for. Most pops leave it out, and the ability decides."""

    multiClass: bool | None = None
    """When true, one object can have several class labels."""

    objectAreaThreshold: float | None = None
    """Drops objects smaller than this fraction of the frame."""

    params: dict[str, Any] | None = None
    """Parameters for the ability, such as the `prompts` of an open-vocabulary one."""

    targetFps: str | None = None
    """How many frames a second of a video this component looks at, as a fraction such as `3/2`."""

    topK: int | None = None
    """Keeps only this many predictions, the ones with the highest confidence."""

    topKClasses: int | None = None
    """Keeps only this many classes for each prediction."""

    toWorld: bool | None = None
    """When true, this component's points also carry world coordinates. The pop needs a
    `depthMap`.
    """
    videoChunkLengthSeconds: float | None = None
    """For an ability that looks at a span of video: the length of each chunk."""

    videoChunkOverlap: float | None = None
    """The share of a chunk that the next one repeats, below 0.5. Repeated frames are billed
    again. A negative share is left out between chunks.
    """

    @staticmethod
    def from_dict(obj: Any) -> 'InferenceComponent':
        assert isinstance(obj, dict)
        type = InferenceComponentType(obj["type"])
        ability = from_union([from_str, from_none], obj.get("ability"))
        abilityUuid = from_union([from_str, from_none], obj.get("abilityUuid"))
        categoryName = from_union([from_str, from_none], obj.get("categoryName"))
        classes = from_union([lambda x: from_list(from_str, x), from_none], obj.get("classes"))
        confidenceThreshold = from_union([from_float, from_none], obj.get("confidenceThreshold"))
        forward = from_union([PopForward.from_dict, from_none], obj.get("forward"))
        hidden = from_union([from_bool, from_none], obj.get("hidden"))
        id = from_union([from_int, from_none], obj.get("id"))
        inferenceTypes = from_union([lambda x: from_list(InferenceType, x), from_none], obj.get("inferenceTypes"))
        multiClass = from_union([from_bool, from_none], obj.get("multiClass"))
        objectAreaThreshold = from_union([from_float, from_none], obj.get("objectAreaThreshold"))
        params = from_union([lambda x: from_dict(lambda x: x, x), from_none], obj.get("params"))
        targetFps = from_union([from_str, from_none], obj.get("targetFps"))
        topK = from_union([from_int, from_none], obj.get("topK"))
        topKClasses = from_union([from_int, from_none], obj.get("topKClasses"))
        toWorld = from_union([from_bool, from_none], obj.get("toWorld"))
        videoChunkLengthSeconds = from_union([from_float, from_none], obj.get("videoChunkLengthSeconds"))
        videoChunkOverlap = from_union([from_float, from_none], obj.get("videoChunkOverlap"))
        return InferenceComponent(type, ability, abilityUuid, categoryName, classes, confidenceThreshold, forward, hidden, id, inferenceTypes, multiClass, objectAreaThreshold, params, targetFps, topK, topKClasses, toWorld, videoChunkLengthSeconds, videoChunkOverlap)

    def to_dict(self) -> dict:
        result: dict = {}
        result["type"] = to_enum(InferenceComponentType, self.type)
        if self.ability is not None:
            result["ability"] = from_union([from_str, from_none], self.ability)
        if self.abilityUuid is not None:
            result["abilityUuid"] = from_union([from_str, from_none], self.abilityUuid)
        if self.categoryName is not None:
            result["categoryName"] = from_union([from_str, from_none], self.categoryName)
        if self.classes is not None:
            result["classes"] = from_union([lambda x: from_list(from_str, x), from_none], self.classes)
        if self.confidenceThreshold is not None:
            result["confidenceThreshold"] = from_union([to_float, from_none], self.confidenceThreshold)
        if self.forward is not None:
            result["forward"] = from_union([lambda x: to_class(PopForward, x), from_none], self.forward)
        if self.hidden is not None:
            result["hidden"] = from_union([from_bool, from_none], self.hidden)
        if self.id is not None:
            result["id"] = from_union([from_int, from_none], self.id)
        if self.inferenceTypes is not None:
            result["inferenceTypes"] = from_union([lambda x: from_list(lambda x: to_enum(InferenceType, x), x), from_none], self.inferenceTypes)
        if self.multiClass is not None:
            result["multiClass"] = from_union([from_bool, from_none], self.multiClass)
        if self.objectAreaThreshold is not None:
            result["objectAreaThreshold"] = from_union([to_float, from_none], self.objectAreaThreshold)
        if self.params is not None:
            result["params"] = from_union([lambda x: from_dict(lambda x: x, x), from_none], self.params)
        if self.targetFps is not None:
            result["targetFps"] = from_union([from_str, from_none], self.targetFps)
        if self.topK is not None:
            result["topK"] = from_union([from_int, from_none], self.topK)
        if self.topKClasses is not None:
            result["topKClasses"] = from_union([from_int, from_none], self.topKClasses)
        if self.toWorld is not None:
            result["toWorld"] = from_union([from_bool, from_none], self.toWorld)
        if self.videoChunkLengthSeconds is not None:
            result["videoChunkLengthSeconds"] = from_union([to_float, from_none], self.videoChunkLengthSeconds)
        if self.videoChunkOverlap is not None:
            result["videoChunkOverlap"] = from_union([to_float, from_none], self.videoChunkOverlap)
        return result


@dataclass
class CameraDistortion:
    """OpenCV Brown-Conrady lens distortion coefficients. All zero, which is also the default,
    is a rectilinear lens.
    """
    k1: float | None = None
    """First radial coefficient."""

    k2: float | None = None
    """Second radial coefficient."""

    k3: float | None = None
    """Third radial coefficient."""

    p1: float | None = None
    """First tangential coefficient."""

    p2: float | None = None
    """Second tangential coefficient."""

    @staticmethod
    def from_dict(obj: Any) -> 'CameraDistortion':
        assert isinstance(obj, dict)
        k1 = from_union([from_float, from_none], obj.get("k1"))
        k2 = from_union([from_float, from_none], obj.get("k2"))
        k3 = from_union([from_float, from_none], obj.get("k3"))
        p1 = from_union([from_float, from_none], obj.get("p1"))
        p2 = from_union([from_float, from_none], obj.get("p2"))
        return CameraDistortion(k1, k2, k3, p1, p2)

    def to_dict(self) -> dict:
        result: dict = {}
        if self.k1 is not None:
            result["k1"] = from_union([to_float, from_none], self.k1)
        if self.k2 is not None:
            result["k2"] = from_union([to_float, from_none], self.k2)
        if self.k3 is not None:
            result["k3"] = from_union([to_float, from_none], self.k3)
        if self.p1 is not None:
            result["p1"] = from_union([to_float, from_none], self.p1)
        if self.p2 is not None:
            result["p2"] = from_union([to_float, from_none], self.p2)
        return result


@dataclass
class CameraExtrinsicsRotation:
    """The camera's rotation as a unit quaternion."""

    w: float
    """Scalar part of the quaternion."""

    x: float
    """X part of the quaternion."""

    y: float
    """Y part of the quaternion."""

    z: float
    """Z part of the quaternion."""

    @staticmethod
    def from_dict(obj: Any) -> 'CameraExtrinsicsRotation':
        assert isinstance(obj, dict)
        w = from_float(obj["w"])
        x = from_float(obj["x"])
        y = from_float(obj["y"])
        z = from_float(obj["z"])
        return CameraExtrinsicsRotation(w, x, y, z)

    def to_dict(self) -> dict:
        result: dict = {}
        result["w"] = to_float(self.w)
        result["x"] = to_float(self.x)
        result["y"] = to_float(self.y)
        result["z"] = to_float(self.z)
        return result


@dataclass
class CameraExtrinsicsTranslation:
    """Where the camera sits, in metres."""

    x: float
    """X position in metres."""

    y: float
    """Y position in metres."""

    z: float
    """Z position in metres."""

    @staticmethod
    def from_dict(obj: Any) -> 'CameraExtrinsicsTranslation':
        assert isinstance(obj, dict)
        x = from_float(obj["x"])
        y = from_float(obj["y"])
        z = from_float(obj["z"])
        return CameraExtrinsicsTranslation(x, y, z)

    def to_dict(self) -> dict:
        result: dict = {}
        result["x"] = to_float(self.x)
        result["y"] = to_float(self.y)
        result["z"] = to_float(self.z)
        return result


@dataclass
class CameraExtrinsics:
    """Where the camera stands in the world, as a camera-to-world pose. Without it, world
    coordinates are in the camera's own frame.
    """
    rotation: CameraExtrinsicsRotation | None = None
    """The camera's rotation as a unit quaternion."""

    translation: CameraExtrinsicsTranslation | None = None
    """Where the camera sits, in metres."""

    @staticmethod
    def from_dict(obj: Any) -> 'CameraExtrinsics':
        assert isinstance(obj, dict)
        rotation = from_union([CameraExtrinsicsRotation.from_dict, from_none], obj.get("rotation"))
        translation = from_union([CameraExtrinsicsTranslation.from_dict, from_none], obj.get("translation"))
        return CameraExtrinsics(rotation, translation)

    def to_dict(self) -> dict:
        result: dict = {}
        if self.rotation is not None:
            result["rotation"] = from_union([lambda x: to_class(CameraExtrinsicsRotation, x), from_none], self.rotation)
        if self.translation is not None:
            result["translation"] = from_union([lambda x: to_class(CameraExtrinsicsTranslation, x), from_none], self.translation)
        return result


@dataclass
class CameraIntrinsics:
    """The lens as a pinhole model. The values are fractions of the frame, not pixels."""

    cx: float
    """Principal point across the frame, as a fraction of the width from 0 to 1. A centred lens
    is 0.5.
    """
    cy: float
    """Principal point down the frame, as a fraction of the height from 0 to 1. A centred lens
    is 0.5.
    """
    fx: float
    """Focal length as a fraction of the frame width."""

    fy: float
    """Focal length as a fraction of the frame height."""

    @staticmethod
    def from_dict(obj: Any) -> 'CameraIntrinsics':
        assert isinstance(obj, dict)
        cx = from_float(obj["cx"])
        cy = from_float(obj["cy"])
        fx = from_float(obj["fx"])
        fy = from_float(obj["fy"])
        return CameraIntrinsics(cx, cy, fx, fy)

    def to_dict(self) -> dict:
        result: dict = {}
        result["cx"] = to_float(self.cx)
        result["cy"] = to_float(self.cy)
        result["fx"] = to_float(self.fx)
        result["fy"] = to_float(self.fy)
        return result


@dataclass
class Camera:
    """Calibration of the camera that made a source, used to turn depth into world coordinates.
    Exactly one of the intrinsics and the horizontal field of view describes the lens.
    """
    distortion: CameraDistortion | None = None
    """OpenCV Brown-Conrady lens distortion coefficients. All zero, which is also the default,
    is a rectilinear lens.
    """
    extrinsics: CameraExtrinsics | None = None
    """Where the camera stands in the world, as a camera-to-world pose. Without it, world
    coordinates are in the camera's own frame.
    """
    hfovDegrees: float | None = None
    """Horizontal field of view in degrees, above 0 and below 180. A shorthand for the
    intrinsics.
    """
    intrinsics: CameraIntrinsics | None = None
    """The lens as a pinhole model. The values are fractions of the frame, not pixels."""

    @staticmethod
    def from_dict(obj: Any) -> 'Camera':
        assert isinstance(obj, dict)
        distortion = from_union([CameraDistortion.from_dict, from_none], obj.get("distortion"))
        extrinsics = from_union([CameraExtrinsics.from_dict, from_none], obj.get("extrinsics"))
        hfovDegrees = from_union([from_float, from_none], obj.get("hfovDegrees"))
        intrinsics = from_union([CameraIntrinsics.from_dict, from_none], obj.get("intrinsics"))
        return Camera(distortion, extrinsics, hfovDegrees, intrinsics)

    def to_dict(self) -> dict:
        result: dict = {}
        if self.distortion is not None:
            result["distortion"] = from_union([lambda x: to_class(CameraDistortion, x), from_none], self.distortion)
        if self.extrinsics is not None:
            result["extrinsics"] = from_union([lambda x: to_class(CameraExtrinsics, x), from_none], self.extrinsics)
        if self.hfovDegrees is not None:
            result["hfovDegrees"] = from_union([to_float, from_none], self.hfovDegrees)
        if self.intrinsics is not None:
            result["intrinsics"] = from_union([lambda x: to_class(CameraIntrinsics, x), from_none], self.intrinsics)
        return result


class RoiRectangleType(Enum):
    rectangle = "rectangle"


@dataclass
class RoiRectangle:
    """A rectangular region."""

    height: float
    """Height, in source pixels."""

    type: RoiRectangleType
    width: float
    """Width, in source pixels."""

    x: float
    """Left edge, in source pixels."""

    y: float
    """Top edge, in source pixels."""

    @staticmethod
    def from_dict(obj: Any) -> 'RoiRectangle':
        assert isinstance(obj, dict)
        height = from_float(obj["height"])
        type = RoiRectangleType(obj["type"])
        width = from_float(obj["width"])
        x = from_float(obj["x"])
        y = from_float(obj["y"])
        return RoiRectangle(height, type, width, x, y)

    def to_dict(self) -> dict:
        result: dict = {}
        result["height"] = to_float(self.height)
        result["type"] = to_enum(RoiRectangleType, self.type)
        result["width"] = to_float(self.width)
        result["x"] = to_float(self.x)
        result["y"] = to_float(self.y)
        return result


@dataclass
class RoiContourPoint:
    """A point of a contour region."""

    x: float
    """Distance from the left edge, in source pixels."""

    y: float
    """Distance from the top edge, in source pixels."""

    @staticmethod
    def from_dict(obj: Any) -> 'RoiContourPoint':
        assert isinstance(obj, dict)
        x = from_float(obj["x"])
        y = from_float(obj["y"])
        return RoiContourPoint(x, y)

    def to_dict(self) -> dict:
        result: dict = {}
        result["x"] = to_float(self.x)
        result["y"] = to_float(self.y)
        return result


class RoiContourType(Enum):
    contour = "contour"


@dataclass
class RoiContour:
    """A region bounded by a ring of points."""

    points: list[RoiContourPoint]
    """The ring's points, in order."""

    type: RoiContourType

    @staticmethod
    def from_dict(obj: Any) -> 'RoiContour':
        assert isinstance(obj, dict)
        points = from_list(RoiContourPoint.from_dict, obj["points"])
        type = RoiContourType(obj["type"])
        return RoiContour(points, type)

    def to_dict(self) -> dict:
        result: dict = {}
        result["points"] = from_list(lambda x: to_class(RoiContourPoint, x), self.points)
        result["type"] = to_enum(RoiContourType, self.type)
        return result


@dataclass
class SourceDefaults:
    """Source options every source of this pop takes, unless the source sets its own.
    
    Source options a pop applies to every source. A source's own options replace them.
    """
    camera: Camera | None = None
    fps: str | None = None
    """How often a video or live stream is processed, as a fraction string: `1/1` is one frame
    per second, `1/2` one every two seconds. Unset, every frame is processed.
    """
    motionDetect: bool | None = None
    """Whether to pause inference while the scene is still."""

    motionGap: int | None = None
    """Seconds of stillness before motion counts as over."""

    motionGridX: int | None = None
    """Grid cells across the frame."""

    motionGridY: int | None = None
    """Grid cells down the frame."""

    motionPostRoll: float | None = None
    """Seconds after motion is over through which frames are looked at, and recorded with a
    source's `recordMotionOnly`. 0 by default. Only for a source with motion detection.
    """
    motionPreRoll: float | None = None
    """Seconds before motion began from which frames are looked at, and recorded with a source's
    `recordMotionOnly`. 0.5 by default. Only for a source with motion detection.
    """
    motionSensitivity: float | None = None
    """How readily a grid cell counts as moved, from 0.0 to 1.0."""

    motionThreshold: float | None = None
    """The fraction of grid cells that must have moved to count as motion, from 0.0 to 1.0."""

    roi: RoiRectangle | RoiContour | None = None

    @staticmethod
    def from_dict(obj: Any) -> 'SourceDefaults':
        assert isinstance(obj, dict)
        camera = from_union([Camera.from_dict, from_none], obj.get("camera"))
        fps = from_union([from_str, from_none], obj.get("fps"))
        motionDetect = from_union([from_bool, from_none], obj.get("motionDetect"))
        motionGap = from_union([from_int, from_none], obj.get("motionGap"))
        motionGridX = from_union([from_int, from_none], obj.get("motionGridX"))
        motionGridY = from_union([from_int, from_none], obj.get("motionGridY"))
        motionPostRoll = from_union([from_float, from_none], obj.get("motionPostRoll"))
        assert motionPostRoll is None or 0 <= motionPostRoll
        assert motionPostRoll is None or motionPostRoll <= 60
        motionPreRoll = from_union([from_float, from_none], obj.get("motionPreRoll"))
        assert motionPreRoll is None or 0 <= motionPreRoll
        assert motionPreRoll is None or motionPreRoll <= 60
        motionSensitivity = from_union([from_float, from_none], obj.get("motionSensitivity"))
        motionThreshold = from_union([from_float, from_none], obj.get("motionThreshold"))
        roi = from_union([lambda x: from_tagged_union("type", {"rectangle": RoiRectangle.from_dict, "contour": RoiContour.from_dict}, x), from_none], obj.get("roi"))
        return SourceDefaults(camera, fps, motionDetect, motionGap, motionGridX, motionGridY, motionPostRoll, motionPreRoll, motionSensitivity, motionThreshold, roi)

    def to_dict(self) -> dict:
        result: dict = {}
        if self.camera is not None:
            result["camera"] = from_union([lambda x: to_class(Camera, x), from_none], self.camera)
        if self.fps is not None:
            result["fps"] = from_union([from_str, from_none], self.fps)
        if self.motionDetect is not None:
            result["motionDetect"] = from_union([from_bool, from_none], self.motionDetect)
        if self.motionGap is not None:
            result["motionGap"] = from_union([from_int, from_none], self.motionGap)
        if self.motionGridX is not None:
            result["motionGridX"] = from_union([from_int, from_none], self.motionGridX)
        if self.motionGridY is not None:
            result["motionGridY"] = from_union([from_int, from_none], self.motionGridY)
        if self.motionPostRoll is not None:
            result["motionPostRoll"] = from_union([to_float, from_none], self.motionPostRoll)
        if self.motionPreRoll is not None:
            result["motionPreRoll"] = from_union([to_float, from_none], self.motionPreRoll)
        if self.motionSensitivity is not None:
            result["motionSensitivity"] = from_union([to_float, from_none], self.motionSensitivity)
        if self.motionThreshold is not None:
            result["motionThreshold"] = from_union([to_float, from_none], self.motionThreshold)
        if self.roi is not None:
            result["roi"] = from_union([lambda x: from_union([lambda x: to_class(RoiRectangle, x), lambda x: to_class(RoiContour, x)], x), from_none], self.roi)
        return result


@dataclass
class PopDepthMap:
    """The depth ability whose frame-level map feeds world coordinates.
    
    The depth ability that makes the frame-level depth map for world coordinates. Set exactly
    one of the ability's name and its UUID.
    """
    ability: str | None = None
    """The depth ability's name or alias."""

    abilityUuid: str | None = None
    """The depth ability's UUID."""

    toWorld: bool | None = None
    """When true, each prediction also carries the depth map, with its world-coordinate point
    cloud.
    """

    @staticmethod
    def from_dict(obj: Any) -> 'PopDepthMap':
        assert isinstance(obj, dict)
        ability = from_union([from_str, from_none], obj.get("ability"))
        abilityUuid = from_union([from_str, from_none], obj.get("abilityUuid"))
        toWorld = from_union([from_bool, from_none], obj.get("toWorld"))
        return PopDepthMap(ability, abilityUuid, toWorld)

    def to_dict(self) -> dict:
        result: dict = {}
        if self.ability is not None:
            result["ability"] = from_union([from_str, from_none], self.ability)
        if self.abilityUuid is not None:
            result["abilityUuid"] = from_union([from_str, from_none], self.abilityUuid)
        if self.toWorld is not None:
            result["toWorld"] = from_union([from_bool, from_none], self.toWorld)
        return result


@dataclass
class Pop:
    """What the pipeline runs: its components, and settings for the whole pipeline."""

    components: list[InferenceComponent | TrackingComponent | ForwardComponent | ContourFinderComponent | ComponentFinderComponent]
    """The components to run."""

    defaults: SourceDefaults | None = None
    """Source options every source of this pop takes, unless the source sets its own."""

    depthMap: PopDepthMap | None = None
    """The depth ability whose frame-level map feeds world coordinates."""

    postTransform: str | None = None
    """A JSONata expression the pipeline applies to the result before it returns it."""

    @staticmethod
    def from_dict(obj: Any) -> 'Pop':
        assert isinstance(obj, dict)
        components = from_list(lambda x: from_tagged_union("type", {"inference": InferenceComponent.from_dict, "tracking": TrackingComponent.from_dict, "forward": ForwardComponent.from_dict, "contour_finder": ContourFinderComponent.from_dict, "component_finder": ComponentFinderComponent.from_dict}, x), obj["components"])
        defaults = from_union([SourceDefaults.from_dict, from_none], obj.get("defaults"))
        depthMap = from_union([PopDepthMap.from_dict, from_none], obj.get("depthMap"))
        postTransform = from_union([from_str, from_none], obj.get("postTransform"))
        return Pop(components, defaults, depthMap, postTransform)

    def to_dict(self) -> dict:
        result: dict = {}
        result["components"] = from_list(lambda x: from_union([lambda x: to_class(InferenceComponent, x), lambda x: to_class(TrackingComponent, x), lambda x: to_class(ForwardComponent, x), lambda x: to_class(ContourFinderComponent, x), lambda x: to_class(ComponentFinderComponent, x)], x), self.components)
        if self.defaults is not None:
            result["defaults"] = from_union([lambda x: to_class(SourceDefaults, x), from_none], self.defaults)
        if self.depthMap is not None:
            result["depthMap"] = from_union([lambda x: to_class(PopDepthMap, x), from_none], self.depthMap)
        if self.postTransform is not None:
            result["postTransform"] = from_union([from_str, from_none], self.postTransform)
        return result


class SetPopType(Enum):
    setPop = "setPop"


@dataclass
class SetPop:
    """Sets the Pop the pipeline runs. Answered with `result` once the pipeline runs it."""

    id: str
    pop: Pop
    type: SetPopType

    @staticmethod
    def from_dict(obj: Any) -> 'SetPop':
        assert isinstance(obj, dict)
        id = from_str(obj["id"])
        assert id is None or 1 <= len(cast(str, obj["id"]))
        pop = Pop.from_dict(obj["pop"])
        type = SetPopType(obj["type"])
        return SetPop(id, pop, type)

    def to_dict(self) -> dict:
        result: dict = {}
        result["id"] = from_str(self.id)
        result["pop"] = to_class(Pop, self.pop)
        result["type"] = to_enum(SetPopType, self.type)
        return result


class PingType(Enum):
    ping = "ping"


@dataclass
class Ping:
    """Asks for a `pong`."""

    id: str
    type: PingType

    @staticmethod
    def from_dict(obj: Any) -> 'Ping':
        assert isinstance(obj, dict)
        id = from_str(obj["id"])
        assert id is None or 1 <= len(cast(str, obj["id"]))
        type = PingType(obj["type"])
        return Ping(id, type)

    def to_dict(self) -> dict:
        result: dict = {}
        result["id"] = from_str(self.id)
        result["type"] = to_enum(PingType, self.type)
        return result


@dataclass
class Dataset:
    """Keeps the recording and its predictions in a dataset. It records for 3600 seconds unless
    `mediaCacheSeconds` says otherwise, which then must be at least 600.
    
    The dataset that keeps a source's recording and predictions.
    """
    uuid: str
    """The dataset's UUID."""

    annotate: bool | None = None
    """Attaches the predictions to the recording as its annotation. True by default."""

    popName: str | None = None
    """Labels the annotation `pop:<popName>`. At most 128 bytes: a letter or digit first, then
    letters, digits, `.`, `_`, `+` and `-`. A short hash of the Pop by default.
    """
    streamId: str | None = None
    """Your own stable id for the camera or stream, to group its runs. At most 255 characters,
    no control characters.
    """
    streamName: str | None = None
    """The stream's name. At most 255 characters, no control characters, and only with
    `streamId`.
    """

    @staticmethod
    def from_dict(obj: Any) -> 'Dataset':
        assert isinstance(obj, dict)
        uuid = from_str(obj["uuid"])
        annotate = from_union([from_bool, from_none], obj.get("annotate"))
        popName = from_union([from_str, from_none], obj.get("popName"))
        streamId = from_union([from_str, from_none], obj.get("streamId"))
        streamName = from_union([from_str, from_none], obj.get("streamName"))
        return Dataset(uuid, annotate, popName, streamId, streamName)

    def to_dict(self) -> dict:
        result: dict = {}
        result["uuid"] = from_str(self.uuid)
        if self.annotate is not None:
            result["annotate"] = from_union([from_bool, from_none], self.annotate)
        if self.popName is not None:
            result["popName"] = from_union([from_str, from_none], self.popName)
        if self.streamId is not None:
            result["streamId"] = from_union([from_str, from_none], self.streamId)
        if self.streamName is not None:
            result["streamName"] = from_union([from_str, from_none], self.streamName)
        return result


class SetSourceEvent(Enum):
    predictionmade = "prediction.made"
    predictiontracked = "prediction.tracked"
    predictionselected = "prediction.selected"


@dataclass
class GroupMemberURL:
    url: str

    @staticmethod
    def from_dict(obj: Any) -> 'GroupMemberURL':
        assert isinstance(obj, dict)
        url = from_str(obj["url"])
        return GroupMemberURL(url)

    def to_dict(self) -> dict:
        result: dict = {}
        result["url"] = from_str(self.url)
        return result


@dataclass
class GroupMemberUploadUpload:
    contentType: str
    bytes: int | None = None

    @staticmethod
    def from_dict(obj: Any) -> 'GroupMemberUploadUpload':
        assert isinstance(obj, dict)
        contentType = from_str(obj["contentType"])
        bytes = from_union([from_int, from_none], obj.get("bytes"))
        assert bytes is None or 0 <= bytes
        return GroupMemberUploadUpload(contentType, bytes)

    def to_dict(self) -> dict:
        result: dict = {}
        result["contentType"] = from_str(self.contentType)
        if self.bytes is not None:
            result["bytes"] = from_union([from_int, from_none], self.bytes)
        return result


@dataclass
class GroupMemberUpload:
    upload: GroupMemberUploadUpload

    @staticmethod
    def from_dict(obj: Any) -> 'GroupMemberUpload':
        assert isinstance(obj, dict)
        upload = GroupMemberUploadUpload.from_dict(obj["upload"])
        return GroupMemberUpload(upload)

    def to_dict(self) -> dict:
        result: dict = {}
        result["upload"] = to_class(GroupMemberUploadUpload, self.upload)
        return result


class SetSourceMode(Enum):
    queue = "queue"
    preempt = "preempt"


@dataclass
class OutputBatch:
    """Sends several events in one request.
    
    Sends events as JSON arrays instead of one for each request.
    """
    maxEvents: int
    """The most events in one request."""

    maxDelay: str | None = None
    """The longest an event waits for its batch to fill, such as `'5s'`. 1 second by default, 1
    minute at most.
    """

    @staticmethod
    def from_dict(obj: Any) -> 'OutputBatch':
        assert isinstance(obj, dict)
        maxEvents = from_int(obj["maxEvents"])
        assert maxEvents is None or 1 <= maxEvents
        assert maxEvents is None or maxEvents <= 1000
        maxDelay = from_union([from_str, from_none], obj.get("maxDelay"))
        return OutputBatch(maxEvents, maxDelay)

    def to_dict(self) -> dict:
        result: dict = {}
        result["maxEvents"] = from_int(self.maxEvents)
        if self.maxDelay is not None:
            result["maxDelay"] = from_union([from_str, from_none], self.maxDelay)
        return result


class OutputEvent(Enum):
    predictionmade = "prediction.made"
    predictiontracked = "prediction.tracked"
    predictionselected = "prediction.selected"
    streamstatuschanged = "stream.status_changed"


class OutputFormat(Enum):
    """How much of each event is sent. `full` by default."""

    full = "full"
    envelopeOnly = "envelopeOnly"
    contentOnly = "contentOnly"


@dataclass
class OutputRetry:
    """How a failed delivery is tried again.
    
    How a delivery that fails is tried again.
    """
    giveUpAfter: str | None = None
    """How long after the first try an event is dropped. 10 minutes by default, 1 hour at most."""

    initialBackoff: str | None = None
    """The first wait before trying again, such as `'1s'`, which is the default."""

    maxBackoff: str | None = None
    """The longest wait between tries. 60 seconds by default, and not less than `initialBackoff`."""

    @staticmethod
    def from_dict(obj: Any) -> 'OutputRetry':
        assert isinstance(obj, dict)
        giveUpAfter = from_union([from_str, from_none], obj.get("giveUpAfter"))
        initialBackoff = from_union([from_str, from_none], obj.get("initialBackoff"))
        maxBackoff = from_union([from_str, from_none], obj.get("maxBackoff"))
        return OutputRetry(giveUpAfter, initialBackoff, maxBackoff)

    def to_dict(self) -> dict:
        result: dict = {}
        if self.giveUpAfter is not None:
            result["giveUpAfter"] = from_union([from_str, from_none], self.giveUpAfter)
        if self.initialBackoff is not None:
            result["initialBackoff"] = from_union([from_str, from_none], self.initialBackoff)
        if self.maxBackoff is not None:
            result["maxBackoff"] = from_union([from_str, from_none], self.maxBackoff)
        return result


class OutputType(Enum):
    webhook = "webhook"


@dataclass
class Webhook:
    """Where the events are sent.
    
    Where a webhook output sends its events.
    """
    url: str
    """The `http` or `https` address that events are sent to."""

    headers: dict[str, str] | None = None
    """Headers sent with each request, such as `Authorization`."""

    timeout: str | None = None
    """How long one request may take, such as `'10s'`."""

    @staticmethod
    def from_dict(obj: Any) -> 'Webhook':
        assert isinstance(obj, dict)
        url = from_str(obj["url"])
        headers = from_union([lambda x: from_dict(from_str, x), from_none], obj.get("headers"))
        timeout = from_union([from_str, from_none], obj.get("timeout"))
        return Webhook(url, headers, timeout)

    def to_dict(self) -> dict:
        result: dict = {}
        result["url"] = from_str(self.url)
        if self.headers is not None:
            result["headers"] = from_union([lambda x: from_dict(from_str, x), from_none], self.headers)
        if self.timeout is not None:
            result["timeout"] = from_union([from_str, from_none], self.timeout)
        return result


@dataclass
class Output:
    """Where a source's results go, besides to you."""

    name: str
    """Names the output in warnings. Each output of a source needs its own."""

    type: OutputType
    webhook: Webhook
    """Where the events are sent."""

    batch: OutputBatch | None = None
    """Sends several events in one request."""

    enabled: bool | None = None
    """False turns the output off. True by default."""

    events: list[OutputEvent] | None = None
    """What the output takes. `stream.status_changed` is the source's start and end. All but
    `prediction.tracked` by default. Name only one of `prediction.made` and
    `prediction.tracked`.
    """
    format: OutputFormat | None = None
    """How much of each event is sent. `full` by default."""

    queue: int | None = None
    """How many events wait for delivery before the oldest is dropped. 0 or left out means 1000."""

    retry: OutputRetry | None = None
    """How a failed delivery is tried again."""

    @staticmethod
    def from_dict(obj: Any) -> 'Output':
        assert isinstance(obj, dict)
        name = from_str(obj["name"])
        assert name is None or 1 <= len(cast(str, obj["name"]))
        type = OutputType(obj["type"])
        webhook = Webhook.from_dict(obj["webhook"])
        batch = from_union([OutputBatch.from_dict, from_none], obj.get("batch"))
        enabled = from_union([from_bool, from_none], obj.get("enabled"))
        events = from_union([lambda x: from_list(OutputEvent, x), from_none], obj.get("events"))
        format = from_union([OutputFormat, from_none], obj.get("format"))
        queue = from_union([from_int, from_none], obj.get("queue"))
        assert queue is None or 0 <= queue
        assert queue is None or queue <= 100000
        retry = from_union([OutputRetry.from_dict, from_none], obj.get("retry"))
        return Output(name, type, webhook, batch, enabled, events, format, queue, retry)

    def to_dict(self) -> dict:
        result: dict = {}
        result["name"] = from_str(self.name)
        result["type"] = to_enum(OutputType, self.type)
        result["webhook"] = to_class(Webhook, self.webhook)
        if self.batch is not None:
            result["batch"] = from_union([lambda x: to_class(OutputBatch, x), from_none], self.batch)
        if self.enabled is not None:
            result["enabled"] = from_union([from_bool, from_none], self.enabled)
        if self.events is not None:
            result["events"] = from_union([lambda x: from_list(lambda x: to_enum(OutputEvent, x), x), from_none], self.events)
        if self.format is not None:
            result["format"] = from_union([lambda x: to_enum(OutputFormat, x), from_none], self.format)
        if self.queue is not None:
            result["queue"] = from_union([from_int, from_none], self.queue)
        if self.retry is not None:
            result["retry"] = from_union([lambda x: to_class(OutputRetry, x), from_none], self.retry)
        return result


@dataclass
class ComponentParams:
    """Parameters for one inference component, set for one source."""

    componentId: int
    """The id of the inference component the values are for."""

    values: dict[str, Any]
    """The parameter values, as a JSON object."""

    @staticmethod
    def from_dict(obj: Any) -> 'ComponentParams':
        assert isinstance(obj, dict)
        componentId = from_int(obj["componentId"])
        values = from_dict(lambda x: x, obj["values"])
        return ComponentParams(componentId, values)

    def to_dict(self) -> dict:
        result: dict = {}
        result["componentId"] = from_int(self.componentId)
        result["values"] = from_dict(lambda x: x, self.values)
        return result


class RecordingQuality(Enum):
    """How much of the frames a recording keeps where EyePop encodes it, as with
    `mediaCacheReencode` or `recordMotionOnly`: `standard` to watch back what happened,
    `high` for small or faint detail, such as a dataset to train on, `highest` for the
    faintest. `standard` by default.
    """
    standard = "standard"
    high = "high"
    highest = "highest"


@dataclass
class TargetResolution:
    """Scales the video or image down to fit inside this box before inference.
    
    A box that frames are scaled down to fit inside. The aspect ratio is kept, nothing is
    scaled up, and a scaled frame has square pixels and even sides.
    """
    height: int
    """Height of the box in pixels."""

    width: int
    """Width of the box in pixels."""

    @staticmethod
    def from_dict(obj: Any) -> 'TargetResolution':
        assert isinstance(obj, dict)
        height = from_int(obj["height"])
        assert height is None or 64 <= height
        assert height is None or height <= 16384
        width = from_int(obj["width"])
        assert width is None or 64 <= width
        assert width is None or width <= 16384
        return TargetResolution(height, width)

    def to_dict(self) -> dict:
        result: dict = {}
        result["height"] = from_int(self.height)
        result["width"] = from_int(self.width)
        return result


class SetSourceType(Enum):
    setSource = "setSource"


@dataclass
class SetSourceUpload:
    contentType: str

    @staticmethod
    def from_dict(obj: Any) -> 'SetSourceUpload':
        assert isinstance(obj, dict)
        contentType = from_str(obj["contentType"])
        return SetSourceUpload(contentType)

    def to_dict(self) -> dict:
        result: dict = {}
        result["contentType"] = from_str(self.contentType)
        return result


class VideoMode(Enum):
    """For an upload only: `buffer` takes in the whole video before it plays, so that it can
    seek in it, and `stream` plays it as it arrives. A video that is not live is buffered by
    default. A live upload cannot be buffered.
    """
    buffer = "buffer"
    stream = "stream"


@dataclass
class SetSource:
    id: str
    type: SetSourceType
    assetUuid: str | None = None
    camera: Camera | None = None
    dataset: Dataset | None = None
    """Keeps the recording and its predictions in a dataset. It records for 3600 seconds unless
    `mediaCacheSeconds` says otherwise, which then must be at least 600.
    """
    events: list[SetSourceEvent] | None = None
    """The predictions sent back to you. All by default. Name only one of `prediction.made` and
    `prediction.tracked`. A photo or group must take `prediction.made`.
    """
    fps: str | None = None
    group: list[GroupMemberURL | GroupMemberUpload] | None = None
    live: bool | None = None
    mediaCacheReencode: bool | None = None
    """Encodes the recording again, with a keyframe every 2 seconds, for a camera that sends
    keyframes too rarely.
    """
    mediaCacheSeconds: int | None = None
    """Records the source and keeps the recording's last this many seconds."""

    mode: SetSourceMode | None = None
    motionDetect: bool | None = None
    """Runs the Pop only while something moves. A group does not take it, or any other motion
    option.
    """
    motionGap: int | None = None
    """Seconds without movement before the motion counts as over. 1 by default, or what the Pop
    sets.
    """
    motionGridX: int | None = None
    """Grid cells across the frame for motion detection. 10 by default, or what the Pop sets."""

    motionGridY: int | None = None
    """Grid cells down the frame for motion detection. 10 by default, or what the Pop sets."""

    motionPostRoll: float | None = None
    """Seconds after motion is over through which frames are looked at, and recorded with
    `recordMotionOnly`. 0 by default, or what the Pop sets. Needs motion detection, from
    `motionDetect` or the Pop.
    """
    motionPreRoll: float | None = None
    """Seconds before motion began from which frames are looked at, and recorded with
    `recordMotionOnly`. 0.5 by default, or what the Pop sets. Needs motion detection, from
    `motionDetect` or the Pop.
    """
    motionSensitivity: float | None = None
    """How little of a grid cell has to change for it to count as moved. Higher reacts to
    smaller changes. 0.75 by default, or what the Pop sets.
    """
    motionThreshold: float | None = None
    """The share of grid cells that must move for the scene to count as moving. 0.01 by default,
    or what the Pop sets.
    """
    outputs: list[Output] | None = None
    """Webhooks that get the source's results while it lasts."""

    paced: bool | None = None
    """For a live upload of a recorded file only: plays it at its own speed instead of as fast
    as it is sent.
    """
    params: list[ComponentParams] | None = None
    realTime: bool | None = None
    """For a live upload only: says that the media is sent as it is captured. A live upload is
    not paced without `paced`, so this changes nothing. Not with `paced`.
    """
    recordingQuality: RecordingQuality | None = None
    """How much of the frames a recording keeps where EyePop encodes it, as with
    `mediaCacheReencode` or `recordMotionOnly`: `standard` to watch back what happened,
    `high` for small or faint detail, such as a dataset to train on, `highest` for the
    faintest. `standard` by default.
    """
    recordMotionOnly: bool | None = None
    """Records only around motion, to the media cache or a dataset. It needs motion detection,
    from `motionDetect` or the Pop, and either `mediaCacheSeconds` or `dataset`. It encodes
    the recording again by itself, so `mediaCacheReencode` cannot be false. A group does not
    take it.
    """
    roi: RoiRectangle | RoiContour | None = None
    targetResolution: TargetResolution | None = None
    """Scales the video or image down to fit inside this box before inference."""

    upload: SetSourceUpload | None = None
    url: str | None = None
    videoMode: VideoMode | None = None
    """For an upload only: `buffer` takes in the whole video before it plays, so that it can
    seek in it, and `stream` plays it as it arrives. A video that is not live is buffered by
    default. A live upload cannot be buffered.
    """

    @staticmethod
    def from_dict(obj: Any) -> 'SetSource':
        assert isinstance(obj, dict)
        id = from_str(obj["id"])
        assert id is None or 1 <= len(cast(str, obj["id"]))
        type = SetSourceType(obj["type"])
        assetUuid = from_union([from_str, from_none], obj.get("assetUuid"))
        camera = from_union([Camera.from_dict, from_none], obj.get("camera"))
        dataset = from_union([Dataset.from_dict, from_none], obj.get("dataset"))
        events = from_union([lambda x: from_list(SetSourceEvent, x), from_none], obj.get("events"))
        fps = from_union([from_str, from_none], obj.get("fps"))
        group = from_union([lambda x: from_list(lambda x: from_union([GroupMemberURL.from_dict, GroupMemberUpload.from_dict], x), x), from_none], obj.get("group"))
        live = from_union([from_bool, from_none], obj.get("live"))
        mediaCacheReencode = from_union([from_bool, from_none], obj.get("mediaCacheReencode"))
        mediaCacheSeconds = from_union([from_int, from_none], obj.get("mediaCacheSeconds"))
        assert mediaCacheSeconds is None or 0 <= mediaCacheSeconds
        mode = from_union([SetSourceMode, from_none], obj.get("mode"))
        motionDetect = from_union([from_bool, from_none], obj.get("motionDetect"))
        motionGap = from_union([from_int, from_none], obj.get("motionGap"))
        assert motionGap is None or 1 <= motionGap
        assert motionGap is None or motionGap <= 60
        motionGridX = from_union([from_int, from_none], obj.get("motionGridX"))
        assert motionGridX is None or 8 <= motionGridX
        assert motionGridX is None or motionGridX <= 32
        motionGridY = from_union([from_int, from_none], obj.get("motionGridY"))
        assert motionGridY is None or 8 <= motionGridY
        assert motionGridY is None or motionGridY <= 32
        motionPostRoll = from_union([from_float, from_none], obj.get("motionPostRoll"))
        assert motionPostRoll is None or 0 <= motionPostRoll
        assert motionPostRoll is None or motionPostRoll <= 60
        motionPreRoll = from_union([from_float, from_none], obj.get("motionPreRoll"))
        assert motionPreRoll is None or 0 <= motionPreRoll
        assert motionPreRoll is None or motionPreRoll <= 60
        motionSensitivity = from_union([from_float, from_none], obj.get("motionSensitivity"))
        assert motionSensitivity is None or 0 <= motionSensitivity
        assert motionSensitivity is None or motionSensitivity <= 1
        motionThreshold = from_union([from_float, from_none], obj.get("motionThreshold"))
        assert motionThreshold is None or 0 <= motionThreshold
        assert motionThreshold is None or motionThreshold <= 1
        outputs = from_union([lambda x: from_list(Output.from_dict, x), from_none], obj.get("outputs"))
        paced = from_union([from_bool, from_none], obj.get("paced"))
        params = from_union([lambda x: from_list(ComponentParams.from_dict, x), from_none], obj.get("params"))
        realTime = from_union([from_bool, from_none], obj.get("realTime"))
        recordingQuality = from_union([RecordingQuality, from_none], obj.get("recordingQuality"))
        recordMotionOnly = from_union([from_bool, from_none], obj.get("recordMotionOnly"))
        roi = from_union([lambda x: from_tagged_union("type", {"rectangle": RoiRectangle.from_dict, "contour": RoiContour.from_dict}, x), from_none], obj.get("roi"))
        targetResolution = from_union([TargetResolution.from_dict, from_none], obj.get("targetResolution"))
        upload = from_union([SetSourceUpload.from_dict, from_none], obj.get("upload"))
        url = from_union([from_str, from_none], obj.get("url"))
        videoMode = from_union([VideoMode, from_none], obj.get("videoMode"))
        return SetSource(id, type, assetUuid, camera, dataset, events, fps, group, live, mediaCacheReencode, mediaCacheSeconds, mode, motionDetect, motionGap, motionGridX, motionGridY, motionPostRoll, motionPreRoll, motionSensitivity, motionThreshold, outputs, paced, params, realTime, recordingQuality, recordMotionOnly, roi, targetResolution, upload, url, videoMode)

    def to_dict(self) -> dict:
        result: dict = {}
        result["id"] = from_str(self.id)
        result["type"] = to_enum(SetSourceType, self.type)
        if self.assetUuid is not None:
            result["assetUuid"] = from_union([from_str, from_none], self.assetUuid)
        if self.camera is not None:
            result["camera"] = from_union([lambda x: to_class(Camera, x), from_none], self.camera)
        if self.dataset is not None:
            result["dataset"] = from_union([lambda x: to_class(Dataset, x), from_none], self.dataset)
        if self.events is not None:
            result["events"] = from_union([lambda x: from_list(lambda x: to_enum(SetSourceEvent, x), x), from_none], self.events)
        if self.fps is not None:
            result["fps"] = from_union([from_str, from_none], self.fps)
        if self.group is not None:
            result["group"] = from_union([lambda x: from_list(lambda x: from_union([lambda x: to_class(GroupMemberURL, x), lambda x: to_class(GroupMemberUpload, x)], x), x), from_none], self.group)
        if self.live is not None:
            result["live"] = from_union([from_bool, from_none], self.live)
        if self.mediaCacheReencode is not None:
            result["mediaCacheReencode"] = from_union([from_bool, from_none], self.mediaCacheReencode)
        if self.mediaCacheSeconds is not None:
            result["mediaCacheSeconds"] = from_union([from_int, from_none], self.mediaCacheSeconds)
        if self.mode is not None:
            result["mode"] = from_union([lambda x: to_enum(SetSourceMode, x), from_none], self.mode)
        if self.motionDetect is not None:
            result["motionDetect"] = from_union([from_bool, from_none], self.motionDetect)
        if self.motionGap is not None:
            result["motionGap"] = from_union([from_int, from_none], self.motionGap)
        if self.motionGridX is not None:
            result["motionGridX"] = from_union([from_int, from_none], self.motionGridX)
        if self.motionGridY is not None:
            result["motionGridY"] = from_union([from_int, from_none], self.motionGridY)
        if self.motionPostRoll is not None:
            result["motionPostRoll"] = from_union([to_float, from_none], self.motionPostRoll)
        if self.motionPreRoll is not None:
            result["motionPreRoll"] = from_union([to_float, from_none], self.motionPreRoll)
        if self.motionSensitivity is not None:
            result["motionSensitivity"] = from_union([to_float, from_none], self.motionSensitivity)
        if self.motionThreshold is not None:
            result["motionThreshold"] = from_union([to_float, from_none], self.motionThreshold)
        if self.outputs is not None:
            result["outputs"] = from_union([lambda x: from_list(lambda x: to_class(Output, x), x), from_none], self.outputs)
        if self.paced is not None:
            result["paced"] = from_union([from_bool, from_none], self.paced)
        if self.params is not None:
            result["params"] = from_union([lambda x: from_list(lambda x: to_class(ComponentParams, x), x), from_none], self.params)
        if self.realTime is not None:
            result["realTime"] = from_union([from_bool, from_none], self.realTime)
        if self.recordingQuality is not None:
            result["recordingQuality"] = from_union([lambda x: to_enum(RecordingQuality, x), from_none], self.recordingQuality)
        if self.recordMotionOnly is not None:
            result["recordMotionOnly"] = from_union([from_bool, from_none], self.recordMotionOnly)
        if self.roi is not None:
            result["roi"] = from_union([lambda x: from_union([lambda x: to_class(RoiRectangle, x), lambda x: to_class(RoiContour, x)], x), from_none], self.roi)
        if self.targetResolution is not None:
            result["targetResolution"] = from_union([lambda x: to_class(TargetResolution, x), from_none], self.targetResolution)
        if self.upload is not None:
            result["upload"] = from_union([lambda x: to_class(SetSourceUpload, x), from_none], self.upload)
        if self.url is not None:
            result["url"] = from_union([from_str, from_none], self.url)
        if self.videoMode is not None:
            result["videoMode"] = from_union([lambda x: to_enum(VideoMode, x), from_none], self.videoMode)
        return result


class UploadedType(Enum):
    uploaded = "uploaded"


@dataclass
class Uploaded:
    """Says the bytes of the current chunked upload, or of one group member, are complete."""

    id: str
    type: UploadedType
    member: int | None = None

    @staticmethod
    def from_dict(obj: Any) -> 'Uploaded':
        assert isinstance(obj, dict)
        id = from_str(obj["id"])
        assert id is None or 1 <= len(cast(str, obj["id"]))
        type = UploadedType(obj["type"])
        member = from_union([from_int, from_none], obj.get("member"))
        assert member is None or 0 <= member
        return Uploaded(id, type, member)

    def to_dict(self) -> dict:
        result: dict = {}
        result["id"] = from_str(self.id)
        result["type"] = to_enum(UploadedType, self.type)
        if self.member is not None:
            result["member"] = from_union([from_int, from_none], self.member)
        return result


class StopSourceType(Enum):
    stopSource = "stopSource"


@dataclass
class StopSource:
    """Stops a source, which then ends with `end` reason `stopped`."""

    id: str
    type: StopSourceType

    @staticmethod
    def from_dict(obj: Any) -> 'StopSource':
        assert isinstance(obj, dict)
        id = from_str(obj["id"])
        assert id is None or 1 <= len(cast(str, obj["id"]))
        type = StopSourceType(obj["type"])
        return StopSource(id, type)

    def to_dict(self) -> dict:
        result: dict = {}
        result["id"] = from_str(self.id)
        result["type"] = to_enum(StopSourceType, self.type)
        return result


class GetGraphFormat(Enum):
    dot = "dot"
    png = "png"
    pdf = "pdf"


class GetGraphType(Enum):
    getGraph = "getGraph"


@dataclass
class GetGraph:
    """Asks for the graph of the running pipeline. Answered with `result`."""

    format: GetGraphFormat
    id: str
    type: GetGraphType
    verbose: bool | None = None

    @staticmethod
    def from_dict(obj: Any) -> 'GetGraph':
        assert isinstance(obj, dict)
        format = GetGraphFormat(obj["format"])
        id = from_str(obj["id"])
        assert id is None or 1 <= len(cast(str, obj["id"]))
        type = GetGraphType(obj["type"])
        verbose = from_union([from_bool, from_none], obj.get("verbose"))
        return GetGraph(format, id, type, verbose)

    def to_dict(self) -> dict:
        result: dict = {}
        result["format"] = to_enum(GetGraphFormat, self.format)
        result["id"] = from_str(self.id)
        result["type"] = to_enum(GetGraphType, self.type)
        if self.verbose is not None:
            result["verbose"] = from_union([from_bool, from_none], self.verbose)
        return result


class QuitType(Enum):
    quit = "quit"


@dataclass
class Quit:
    """Asks the server to close the socket."""

    id: str
    type: QuitType

    @staticmethod
    def from_dict(obj: Any) -> 'Quit':
        assert isinstance(obj, dict)
        id = from_str(obj["id"])
        assert id is None or 1 <= len(cast(str, obj["id"]))
        type = QuitType(obj["type"])
        return Quit(id, type)

    def to_dict(self) -> dict:
        result: dict = {}
        result["id"] = from_str(self.id)
        result["type"] = to_enum(QuitType, self.type)
        return result


class CommandResultType(Enum):
    result = "result"


@dataclass
class CommandResult:
    """The answer to a command. Its other members depend on the command."""

    id: str
    type: CommandResultType

    @staticmethod
    def from_dict(obj: Any) -> 'CommandResult':
        assert isinstance(obj, dict)
        id = from_str(obj["id"])
        assert id is None or 1 <= len(cast(str, obj["id"]))
        type = CommandResultType(obj["type"])
        return CommandResult(id, type)

    def to_dict(self) -> dict:
        result: dict = {}
        result["id"] = from_str(self.id)
        result["type"] = to_enum(CommandResultType, self.type)
        return result


class SendType(Enum):
    send = "send"


@dataclass
class Send:
    """A chunked upload may send its bytes, up to `credit`."""

    id: str
    type: SendType
    credit: int | None = None
    member: int | None = None

    @staticmethod
    def from_dict(obj: Any) -> 'Send':
        assert isinstance(obj, dict)
        id = from_str(obj["id"])
        assert id is None or 1 <= len(cast(str, obj["id"]))
        type = SendType(obj["type"])
        credit = from_union([from_int, from_none], obj.get("credit"))
        assert credit is None or 0 <= credit
        member = from_union([from_int, from_none], obj.get("member"))
        assert member is None or 0 <= member
        return Send(id, type, credit, member)

    def to_dict(self) -> dict:
        result: dict = {}
        result["id"] = from_str(self.id)
        result["type"] = to_enum(SendType, self.type)
        if self.credit is not None:
            result["credit"] = from_union([from_int, from_none], self.credit)
        if self.member is not None:
            result["member"] = from_union([from_int, from_none], self.member)
        return result


class CreditType(Enum):
    credit = "credit"


@dataclass
class Credit:
    """A chunked upload may send `bytes` more. Never dropped."""

    id: str
    type: CreditType
    bytes: int | None = None
    member: int | None = None

    @staticmethod
    def from_dict(obj: Any) -> 'Credit':
        assert isinstance(obj, dict)
        id = from_str(obj["id"])
        assert id is None or 1 <= len(cast(str, obj["id"]))
        type = CreditType(obj["type"])
        bytes = from_union([from_int, from_none], obj.get("bytes"))
        assert bytes is None or 0 <= bytes
        member = from_union([from_int, from_none], obj.get("member"))
        assert member is None or 0 <= member
        return Credit(id, type, bytes, member)

    def to_dict(self) -> dict:
        result: dict = {}
        result["id"] = from_str(self.id)
        result["type"] = to_enum(CreditType, self.type)
        if self.bytes is not None:
            result["bytes"] = from_union([from_int, from_none], self.bytes)
        if self.member is not None:
            result["member"] = from_union([from_int, from_none], self.member)
        return result


class StartMessageType(Enum):
    start = "start"


@dataclass
class StartMessage:
    """The pipeline began to play the source."""

    id: str
    """The id of the source the message belongs to."""

    type: StartMessageType
    mediaId: str | None = None
    """On a source that records to the media cache: the id that reads the recording back."""

    @staticmethod
    def from_dict(obj: Any) -> 'StartMessage':
        assert isinstance(obj, dict)
        id = from_str(obj["id"])
        assert id is None or 1 <= len(cast(str, obj["id"]))
        type = StartMessageType(obj["type"])
        mediaId = from_union([from_str, from_none], obj.get("mediaId"))
        assert mediaId is None or 1 <= len(cast(str, obj.get("mediaId")))
        return StartMessage(id, type, mediaId)

    def to_dict(self) -> dict:
        result: dict = {}
        result["id"] = from_str(self.id)
        result["type"] = to_enum(StartMessageType, self.type)
        if self.mediaId is not None:
            result["mediaId"] = from_union([from_str, from_none], self.mediaId)
        return result


@dataclass
class PredictedClass:
    """A label with a confidence."""

    category: str | None = None
    """The category of the label."""

    classLabel: str | None = None
    """The label."""

    confidence: float | None = None
    """The model's confidence."""

    @staticmethod
    def from_dict(obj: Any) -> 'PredictedClass':
        assert isinstance(obj, dict)
        category = from_union([from_str, from_none], obj.get("category"))
        classLabel = from_union([from_str, from_none], obj.get("classLabel"))
        confidence = from_union([from_float, from_none], obj.get("confidence"))
        return PredictedClass(category, classLabel, confidence)

    def to_dict(self) -> dict:
        result: dict = {}
        if self.category is not None:
            result["category"] = from_union([from_str, from_none], self.category)
        if self.classLabel is not None:
            result["classLabel"] = from_union([from_str, from_none], self.classLabel)
        if self.confidence is not None:
            result["confidence"] = from_union([to_float, from_none], self.confidence)
        return result


@dataclass
class Depth:
    """The frame-level depth map.
    
    A frame-level depth map. The values and the world coordinates are base64 text. Semantic
    is an open string, so a value a newer pipeline adds is kept.
    """
    height: int | None = None
    """Height of the map, in pixels."""

    semantic: str | None = None
    """What the values mean. An open string."""

    values: str | None = None
    """The map's values, as base64 text."""

    width: int | None = None
    """Width of the map, in pixels."""

    world: str | None = None
    """World coordinates of the map's pixels, as base64 text. Present when the pop's depth map
    sets to-world.
    """

    @staticmethod
    def from_dict(obj: Any) -> 'Depth':
        assert isinstance(obj, dict)
        height = from_union([from_int, from_none], obj.get("height"))
        semantic = from_union([from_str, from_none], obj.get("semantic"))
        values = from_union([from_str, from_none], obj.get("values"))
        width = from_union([from_int, from_none], obj.get("width"))
        world = from_union([from_str, from_none], obj.get("world"))
        return Depth(height, semantic, values, width, world)

    def to_dict(self) -> dict:
        result: dict = {}
        if self.height is not None:
            result["height"] = from_union([from_int, from_none], self.height)
        if self.semantic is not None:
            result["semantic"] = from_union([from_str, from_none], self.semantic)
        if self.values is not None:
            result["values"] = from_union([from_str, from_none], self.values)
        if self.width is not None:
            result["width"] = from_union([from_int, from_none], self.width)
        if self.world is not None:
            result["world"] = from_union([from_str, from_none], self.world)
        return result


@dataclass
class PredictedKeyPoint:
    """One key point. Its coordinates are in source pixels, with the origin at the top left of
    the frame.
    
    A point in source pixels, with the origin at the top left of the frame. Z is
    model-relative depth; the world coordinates are in metres and absent for a point the
    pipeline could not place.
    """
    category: str | None = None
    """The category of the key point."""

    classLabel: str | None = None
    """The key point's name."""

    confidence: float | None = None
    """The model's confidence."""

    visible: bool | None = None
    """Whether the key point is visible."""

    worldX: float | None = None
    """X in metres. Absent for a point the pipeline could not place."""

    worldY: float | None = None
    """Y in metres. Absent for a point the pipeline could not place."""

    worldZ: float | None = None
    """Z in metres. Absent for a point the pipeline could not place."""

    x: float | None = None
    """Distance from the left edge of the frame, in source pixels."""

    y: float | None = None
    """Distance from the top edge of the frame, in source pixels."""

    z: float | None = None
    """Model-relative depth."""

    @staticmethod
    def from_dict(obj: Any) -> 'PredictedKeyPoint':
        assert isinstance(obj, dict)
        category = from_union([from_str, from_none], obj.get("category"))
        classLabel = from_union([from_str, from_none], obj.get("classLabel"))
        confidence = from_union([from_float, from_none], obj.get("confidence"))
        visible = from_union([from_bool, from_none], obj.get("visible"))
        worldX = from_union([from_float, from_none], obj.get("worldX"))
        worldY = from_union([from_float, from_none], obj.get("worldY"))
        worldZ = from_union([from_float, from_none], obj.get("worldZ"))
        x = from_union([from_float, from_none], obj.get("x"))
        y = from_union([from_float, from_none], obj.get("y"))
        z = from_union([from_float, from_none], obj.get("z"))
        return PredictedKeyPoint(category, classLabel, confidence, visible, worldX, worldY, worldZ, x, y, z)

    def to_dict(self) -> dict:
        result: dict = {}
        if self.category is not None:
            result["category"] = from_union([from_str, from_none], self.category)
        if self.classLabel is not None:
            result["classLabel"] = from_union([from_str, from_none], self.classLabel)
        if self.confidence is not None:
            result["confidence"] = from_union([to_float, from_none], self.confidence)
        if self.visible is not None:
            result["visible"] = from_union([from_bool, from_none], self.visible)
        if self.worldX is not None:
            result["worldX"] = from_union([to_float, from_none], self.worldX)
        if self.worldY is not None:
            result["worldY"] = from_union([to_float, from_none], self.worldY)
        if self.worldZ is not None:
            result["worldZ"] = from_union([to_float, from_none], self.worldZ)
        if self.x is not None:
            result["x"] = from_union([to_float, from_none], self.x)
        if self.y is not None:
            result["y"] = from_union([to_float, from_none], self.y)
        if self.z is not None:
            result["z"] = from_union([to_float, from_none], self.z)
        return result


@dataclass
class PredictedKeyPoints:
    """A group of key points, such as the joints of one body."""

    category: str | None = None
    """The category of the group."""

    confidence: float | None = None
    """The model's confidence for the group."""

    points: list[PredictedKeyPoint] | None = None
    """The key points, with coordinates in source pixels."""

    @staticmethod
    def from_dict(obj: Any) -> 'PredictedKeyPoints':
        assert isinstance(obj, dict)
        category = from_union([from_str, from_none], obj.get("category"))
        confidence = from_union([from_float, from_none], obj.get("confidence"))
        points = from_union([lambda x: from_list(PredictedKeyPoint.from_dict, x), from_none], obj.get("points"))
        return PredictedKeyPoints(category, confidence, points)

    def to_dict(self) -> dict:
        result: dict = {}
        if self.category is not None:
            result["category"] = from_union([from_str, from_none], self.category)
        if self.confidence is not None:
            result["confidence"] = from_union([to_float, from_none], self.confidence)
        if self.points is not None:
            result["points"] = from_union([lambda x: from_list(lambda x: to_class(PredictedKeyPoint, x), x), from_none], self.points)
        return result


@dataclass
class Point:
    """A point in source pixels, with the origin at the top left of the frame. Z is
    model-relative depth; the world coordinates are in metres and absent for a point the
    pipeline could not place.
    """
    worldX: float | None = None
    """X in metres. Absent for a point the pipeline could not place."""

    worldY: float | None = None
    """Y in metres. Absent for a point the pipeline could not place."""

    worldZ: float | None = None
    """Z in metres. Absent for a point the pipeline could not place."""

    x: float | None = None
    """Distance from the left edge of the frame, in source pixels."""

    y: float | None = None
    """Distance from the top edge of the frame, in source pixels."""

    z: float | None = None
    """Model-relative depth."""

    @staticmethod
    def from_dict(obj: Any) -> 'Point':
        assert isinstance(obj, dict)
        worldX = from_union([from_float, from_none], obj.get("worldX"))
        worldY = from_union([from_float, from_none], obj.get("worldY"))
        worldZ = from_union([from_float, from_none], obj.get("worldZ"))
        x = from_union([from_float, from_none], obj.get("x"))
        y = from_union([from_float, from_none], obj.get("y"))
        z = from_union([from_float, from_none], obj.get("z"))
        return Point(worldX, worldY, worldZ, x, y, z)

    def to_dict(self) -> dict:
        result: dict = {}
        if self.worldX is not None:
            result["worldX"] = from_union([to_float, from_none], self.worldX)
        if self.worldY is not None:
            result["worldY"] = from_union([to_float, from_none], self.worldY)
        if self.worldZ is not None:
            result["worldZ"] = from_union([to_float, from_none], self.worldZ)
        if self.x is not None:
            result["x"] = from_union([to_float, from_none], self.x)
        if self.y is not None:
            result["y"] = from_union([to_float, from_none], self.y)
        if self.z is not None:
            result["z"] = from_union([to_float, from_none], self.z)
        return result


@dataclass
class PredictedMesh:
    """A mesh of points. Its coordinates are in source pixels, with the origin at the top left
    of the frame.
    """
    category: str | None = None
    """The category of the mesh."""

    confidence: float | None = None
    """The model's confidence for the mesh."""

    points: list[Point] | None = None
    """The mesh's points."""

    @staticmethod
    def from_dict(obj: Any) -> 'PredictedMesh':
        assert isinstance(obj, dict)
        category = from_union([from_str, from_none], obj.get("category"))
        confidence = from_union([from_float, from_none], obj.get("confidence"))
        points = from_union([lambda x: from_list(Point.from_dict, x), from_none], obj.get("points"))
        return PredictedMesh(category, confidence, points)

    def to_dict(self) -> dict:
        result: dict = {}
        if self.category is not None:
            result["category"] = from_union([from_str, from_none], self.category)
        if self.confidence is not None:
            result["confidence"] = from_union([to_float, from_none], self.confidence)
        if self.points is not None:
            result["points"] = from_union([lambda x: from_list(lambda x: to_class(Point, x), x), from_none], self.points)
        return result


@dataclass
class Motion:
    """A stretch of motion in the media."""

    begintimestamp: int | None = None
    """When the motion began, in nanoseconds from the start of the media."""

    finishedtimestamp: int | None = None
    """When the motion was over, in nanoseconds from the start of the media. Absent while it
    lasts.
    """

    @staticmethod
    def from_dict(obj: Any) -> 'Motion':
        assert isinstance(obj, dict)
        begintimestamp = from_union([from_int, from_none], obj.get("begin_timestamp"))
        finishedtimestamp = from_union([from_int, from_none], obj.get("finished_timestamp"))
        return Motion(begintimestamp, finishedtimestamp)

    def to_dict(self) -> dict:
        result: dict = {}
        if self.begintimestamp is not None:
            result["begin_timestamp"] = from_union([from_int, from_none], self.begintimestamp)
        if self.finishedtimestamp is not None:
            result["finished_timestamp"] = from_union([from_int, from_none], self.finishedtimestamp)
        return result


@dataclass
class Contour:
    """A closed outline of points in source pixels, with optional holes."""

    cutouts: list[list[Point]] | None = None
    """Inner rings cut out of the contour, each a list of points."""

    points: list[Point] | None = None
    """The points of the outer ring, in order."""

    @staticmethod
    def from_dict(obj: Any) -> 'Contour':
        assert isinstance(obj, dict)
        cutouts = from_union([lambda x: from_list(lambda x: from_list(Point.from_dict, x), x), from_none], obj.get("cutouts"))
        points = from_union([lambda x: from_list(Point.from_dict, x), from_none], obj.get("points"))
        return Contour(cutouts, points)

    def to_dict(self) -> dict:
        result: dict = {}
        if self.cutouts is not None:
            result["cutouts"] = from_union([lambda x: from_list(lambda x: from_list(lambda x: to_class(Point, x), x), x), from_none], self.cutouts)
        if self.points is not None:
            result["points"] = from_union([lambda x: from_list(lambda x: to_class(Point, x), x), from_none], self.points)
        return result


@dataclass
class Mask:
    """The object's segmentation mask.
    
    The bitmap and the world coordinates are base64 text.
    """
    bitmap: str | None = None
    """The bitmap, as base64 text."""

    height: int | None = None
    """Height of the bitmap, in pixels."""

    stride: int | None = None
    """Bytes per row of the bitmap."""

    width: int | None = None
    """Width of the bitmap, in pixels."""

    world: str | None = None
    """World coordinates of the mask pixels, as base64 text."""

    @staticmethod
    def from_dict(obj: Any) -> 'Mask':
        assert isinstance(obj, dict)
        bitmap = from_union([from_str, from_none], obj.get("bitmap"))
        height = from_union([from_int, from_none], obj.get("height"))
        stride = from_union([from_int, from_none], obj.get("stride"))
        width = from_union([from_int, from_none], obj.get("width"))
        world = from_union([from_str, from_none], obj.get("world"))
        return Mask(bitmap, height, stride, width, world)

    def to_dict(self) -> dict:
        result: dict = {}
        if self.bitmap is not None:
            result["bitmap"] = from_union([from_str, from_none], self.bitmap)
        if self.height is not None:
            result["height"] = from_union([from_int, from_none], self.height)
        if self.stride is not None:
            result["stride"] = from_union([from_int, from_none], self.stride)
        if self.width is not None:
            result["width"] = from_union([from_int, from_none], self.width)
        if self.world is not None:
            result["world"] = from_union([from_str, from_none], self.world)
        return result


@dataclass
class PredictedText:
    """Text read from a frame or an object."""

    category: str | None = None
    """The category of the text."""

    confidence: float | None = None
    """The model's confidence."""

    text: str | None = None
    """The text."""

    @staticmethod
    def from_dict(obj: Any) -> 'PredictedText':
        assert isinstance(obj, dict)
        category = from_union([from_str, from_none], obj.get("category"))
        confidence = from_union([from_float, from_none], obj.get("confidence"))
        text = from_union([from_str, from_none], obj.get("text"))
        return PredictedText(category, confidence, text)

    def to_dict(self) -> dict:
        result: dict = {}
        if self.category is not None:
            result["category"] = from_union([from_str, from_none], self.category)
        if self.confidence is not None:
            result["confidence"] = from_union([to_float, from_none], self.confidence)
        if self.text is not None:
            result["text"] = from_union([from_str, from_none], self.text)
        return result


@dataclass
class PredictedObject:
    """An object found in a frame. Its box is in source pixels, with the origin at the top left
    of the frame. Results for the object nest inside it.
    """
    category: str | None = None
    """The category of the result."""

    classes: list[PredictedClass] | None = None
    """Further labels for the object."""

    classLabel: str | None = None
    """The object's class, such as person."""

    confidence: float | None = None
    """The model's confidence."""

    contours: list[Contour] | None = None
    """The object's contours, in source pixels."""

    details: list[dict[str, Any]] | None = None
    """Further results of the abilities, as raw JSON objects. The SDK does not type them."""

    globalObjectId: int | None = None
    """The pipeline's global id for the object, when it assigns one."""

    height: float | None = None
    """Height of the bounding box, in source pixels."""

    keyPoints: list[PredictedKeyPoints] | None = None
    """Groups of key points found on the object."""

    mask: Mask | None = None
    """The object's segmentation mask."""

    meshes: list[PredictedMesh] | None = None
    """Meshes found on the object."""

    objects: 'list[PredictedObject] | None' = None
    """Objects found inside this object."""

    orientation: float | None = None
    """The object's orientation, as the pipeline reports it."""

    outline: list[Point] | None = None
    """The object's outline, as points in source pixels."""

    texts: list[PredictedText] | None = None
    """Text found in the object."""

    trackId: int | None = None
    """The track the object belongs to, when the pipeline tracks it. It stays the same across
    frames.
    """
    width: float | None = None
    """Width of the bounding box, in source pixels."""

    x: float | None = None
    """Left edge of the bounding box, in source pixels."""

    y: float | None = None
    """Top edge of the bounding box, in source pixels."""

    @staticmethod
    def from_dict(obj: Any) -> 'PredictedObject':
        assert isinstance(obj, dict)
        category = from_union([from_str, from_none], obj.get("category"))
        classes = from_union([lambda x: from_list(PredictedClass.from_dict, x), from_none], obj.get("classes"))
        classLabel = from_union([from_str, from_none], obj.get("classLabel"))
        confidence = from_union([from_float, from_none], obj.get("confidence"))
        contours = from_union([lambda x: from_list(Contour.from_dict, x), from_none], obj.get("contours"))
        details = from_union([lambda x: from_list(lambda x: from_dict(lambda x: x, x), x), from_none], obj.get("details"))
        globalObjectId = from_union([from_int, from_none], obj.get("globalObjectId"))
        height = from_union([from_float, from_none], obj.get("height"))
        keyPoints = from_union([lambda x: from_list(PredictedKeyPoints.from_dict, x), from_none], obj.get("keyPoints"))
        mask = from_union([Mask.from_dict, from_none], obj.get("mask"))
        meshes = from_union([lambda x: from_list(PredictedMesh.from_dict, x), from_none], obj.get("meshes"))
        objects = from_union([lambda x: from_list(PredictedObject.from_dict, x), from_none], obj.get("objects"))
        orientation = from_union([from_float, from_none], obj.get("orientation"))
        outline = from_union([lambda x: from_list(Point.from_dict, x), from_none], obj.get("outline"))
        texts = from_union([lambda x: from_list(PredictedText.from_dict, x), from_none], obj.get("texts"))
        trackId = from_union([from_int, from_none], obj.get("trackId"))
        width = from_union([from_float, from_none], obj.get("width"))
        x = from_union([from_float, from_none], obj.get("x"))
        y = from_union([from_float, from_none], obj.get("y"))
        return PredictedObject(category, classes, classLabel, confidence, contours, details, globalObjectId, height, keyPoints, mask, meshes, objects, orientation, outline, texts, trackId, width, x, y)

    def to_dict(self) -> dict:
        result: dict = {}
        if self.category is not None:
            result["category"] = from_union([from_str, from_none], self.category)
        if self.classes is not None:
            result["classes"] = from_union([lambda x: from_list(lambda x: to_class(PredictedClass, x), x), from_none], self.classes)
        if self.classLabel is not None:
            result["classLabel"] = from_union([from_str, from_none], self.classLabel)
        if self.confidence is not None:
            result["confidence"] = from_union([to_float, from_none], self.confidence)
        if self.contours is not None:
            result["contours"] = from_union([lambda x: from_list(lambda x: to_class(Contour, x), x), from_none], self.contours)
        if self.details is not None:
            result["details"] = from_union([lambda x: from_list(lambda x: from_dict(lambda x: x, x), x), from_none], self.details)
        if self.globalObjectId is not None:
            result["globalObjectId"] = from_union([from_int, from_none], self.globalObjectId)
        if self.height is not None:
            result["height"] = from_union([to_float, from_none], self.height)
        if self.keyPoints is not None:
            result["keyPoints"] = from_union([lambda x: from_list(lambda x: to_class(PredictedKeyPoints, x), x), from_none], self.keyPoints)
        if self.mask is not None:
            result["mask"] = from_union([lambda x: to_class(Mask, x), from_none], self.mask)
        if self.meshes is not None:
            result["meshes"] = from_union([lambda x: from_list(lambda x: to_class(PredictedMesh, x), x), from_none], self.meshes)
        if self.objects is not None:
            result["objects"] = from_union([lambda x: from_list(lambda x: to_class(PredictedObject, x), x), from_none], self.objects)
        if self.orientation is not None:
            result["orientation"] = from_union([to_float, from_none], self.orientation)
        if self.outline is not None:
            result["outline"] = from_union([lambda x: from_list(lambda x: to_class(Point, x), x), from_none], self.outline)
        if self.texts is not None:
            result["texts"] = from_union([lambda x: from_list(lambda x: to_class(PredictedText, x), x), from_none], self.texts)
        if self.trackId is not None:
            result["trackId"] = from_union([from_int, from_none], self.trackId)
        if self.width is not None:
            result["width"] = from_union([to_float, from_none], self.width)
        if self.x is not None:
            result["x"] = from_union([to_float, from_none], self.x)
        if self.y is not None:
            result["y"] = from_union([to_float, from_none], self.y)
        return result


@dataclass
class PredictedTokens:
    """A sequence of model tokens. The SDK does not decode them."""

    category: str | None = None
    """The category of the tokens."""

    confidence: float | None = None
    """The model's confidence."""

    tokens: list[int] | None = None
    """The token ids as the server reports them, raw and not decoded by the SDK."""

    @staticmethod
    def from_dict(obj: Any) -> 'PredictedTokens':
        assert isinstance(obj, dict)
        category = from_union([from_str, from_none], obj.get("category"))
        confidence = from_union([from_float, from_none], obj.get("confidence"))
        tokens = from_union([lambda x: from_list(from_int, x), from_none], obj.get("tokens"))
        return PredictedTokens(category, confidence, tokens)

    def to_dict(self) -> dict:
        result: dict = {}
        if self.category is not None:
            result["category"] = from_union([from_str, from_none], self.category)
        if self.confidence is not None:
            result["confidence"] = from_union([to_float, from_none], self.confidence)
        if self.tokens is not None:
            result["tokens"] = from_union([lambda x: from_list(from_int, x), from_none], self.tokens)
        return result


@dataclass
class TrackEvent:
    """A track that started or ended at a frame."""

    endedat: int | None = None
    """When the track ended, in nanoseconds. Absent when not known."""

    isended: bool | None = None
    """True when the track ended."""

    startedat: int | None = None
    """When the track started, in nanoseconds. Absent when not known."""

    trackid: int | None = None
    """The track's id, as the track id of its objects."""

    @staticmethod
    def from_dict(obj: Any) -> 'TrackEvent':
        assert isinstance(obj, dict)
        endedat = from_union([from_int, from_none], obj.get("ended_at"))
        isended = from_union([from_bool, from_none], obj.get("is_ended"))
        startedat = from_union([from_int, from_none], obj.get("started_at"))
        trackid = from_union([from_int, from_none], obj.get("track_id"))
        return TrackEvent(endedat, isended, startedat, trackid)

    def to_dict(self) -> dict:
        result: dict = {}
        if self.endedat is not None:
            result["ended_at"] = from_union([from_int, from_none], self.endedat)
        if self.isended is not None:
            result["is_ended"] = from_union([from_bool, from_none], self.isended)
        if self.startedat is not None:
            result["started_at"] = from_union([from_int, from_none], self.startedat)
        if self.trackid is not None:
            result["track_id"] = from_union([from_int, from_none], self.trackid)
        return result


@dataclass
class Prediction:
    """One processed frame, prediction format v4. Every member is optional and unknown members
    are kept. The raw output, features and embeddings are not typed: they stay in the
    original JSON.
    """
    capturedat: int | None = None
    """When the media was captured, as the pipeline reports it. Present only when the source
    gives it.
    """
    classes: list[PredictedClass] | None = None
    """Labels for the frame as a whole."""

    computeunits: float | None = None
    """Compute units the frame's remote calls used, in whole units. Absent when they used none."""

    depth: Depth | None = None
    """The frame-level depth map."""

    details: list[dict[str, Any]] | None = None
    """Further results of the abilities, as raw JSON objects. The SDK does not type them."""

    duration: int | None = None
    """The length of media this prediction covers, as the pipeline reports it."""

    keyPoints: list[PredictedKeyPoints] | None = None
    """Groups of key points found in the frame."""

    meshes: list[PredictedMesh] | None = None
    """Meshes found in the frame."""

    millicomputeunits: int | None = None
    """The same in milli compute units."""

    motions: list[Motion] | None = None
    """The motion the frame belongs to, on a source with motion detection."""

    objects: list[PredictedObject] | None = None
    """The objects found in the frame."""

    offset: int | None = None
    """A media-specific offset. For video, the frame number."""

    seconds: float | None = None
    """The timestamp in seconds."""

    selected: bool | None = None
    """True on a selected prediction. It describes an earlier frame and arrives after later
    ones, so skip it when counting frames. The track id of its selected object links it to
    the predictions of that track.
    """
    sourceheight: int | None = None
    """Height in pixels of the coordinate system of every coordinate in this prediction: the
    source frame.
    """
    sourceid: str | None = None
    """Identifies the source media, as the pipeline reports it."""

    sourcewidth: int | None = None
    """Width in pixels of the coordinate system of every coordinate in this prediction: the
    source frame.
    """
    texts: list[PredictedText] | None = None
    """Text found in the frame."""

    timestamp: int | None = None
    """When the frame occurs, in nanoseconds from the start of the media."""

    tokens: list[PredictedTokens] | None = None
    """Model token sequences found in the frame."""

    trackevents: list[TrackEvent] | None = None
    """Tracks that started or ended at this frame."""

    @staticmethod
    def from_dict(obj: Any) -> 'Prediction':
        assert isinstance(obj, dict)
        capturedat = from_union([from_int, from_none], obj.get("captured_at"))
        classes = from_union([lambda x: from_list(PredictedClass.from_dict, x), from_none], obj.get("classes"))
        computeunits = from_union([from_float, from_none], obj.get("compute_units"))
        depth = from_union([Depth.from_dict, from_none], obj.get("depth"))
        details = from_union([lambda x: from_list(lambda x: from_dict(lambda x: x, x), x), from_none], obj.get("details"))
        duration = from_union([from_int, from_none], obj.get("duration"))
        keyPoints = from_union([lambda x: from_list(PredictedKeyPoints.from_dict, x), from_none], obj.get("keyPoints"))
        meshes = from_union([lambda x: from_list(PredictedMesh.from_dict, x), from_none], obj.get("meshes"))
        millicomputeunits = from_union([from_int, from_none], obj.get("milli_compute_units"))
        motions = from_union([lambda x: from_list(Motion.from_dict, x), from_none], obj.get("motions"))
        objects = from_union([lambda x: from_list(PredictedObject.from_dict, x), from_none], obj.get("objects"))
        offset = from_union([from_int, from_none], obj.get("offset"))
        seconds = from_union([from_float, from_none], obj.get("seconds"))
        selected = from_union([from_bool, from_none], obj.get("selected"))
        sourceheight = from_union([from_int, from_none], obj.get("source_height"))
        sourceid = from_union([from_str, from_none], obj.get("source_id"))
        sourcewidth = from_union([from_int, from_none], obj.get("source_width"))
        texts = from_union([lambda x: from_list(PredictedText.from_dict, x), from_none], obj.get("texts"))
        timestamp = from_union([from_int, from_none], obj.get("timestamp"))
        tokens = from_union([lambda x: from_list(PredictedTokens.from_dict, x), from_none], obj.get("tokens"))
        trackevents = from_union([lambda x: from_list(TrackEvent.from_dict, x), from_none], obj.get("track_events"))
        return Prediction(capturedat, classes, computeunits, depth, details, duration, keyPoints, meshes, millicomputeunits, motions, objects, offset, seconds, selected, sourceheight, sourceid, sourcewidth, texts, timestamp, tokens, trackevents)

    def to_dict(self) -> dict:
        result: dict = {}
        if self.capturedat is not None:
            result["captured_at"] = from_union([from_int, from_none], self.capturedat)
        if self.classes is not None:
            result["classes"] = from_union([lambda x: from_list(lambda x: to_class(PredictedClass, x), x), from_none], self.classes)
        if self.computeunits is not None:
            result["compute_units"] = from_union([to_float, from_none], self.computeunits)
        if self.depth is not None:
            result["depth"] = from_union([lambda x: to_class(Depth, x), from_none], self.depth)
        if self.details is not None:
            result["details"] = from_union([lambda x: from_list(lambda x: from_dict(lambda x: x, x), x), from_none], self.details)
        if self.duration is not None:
            result["duration"] = from_union([from_int, from_none], self.duration)
        if self.keyPoints is not None:
            result["keyPoints"] = from_union([lambda x: from_list(lambda x: to_class(PredictedKeyPoints, x), x), from_none], self.keyPoints)
        if self.meshes is not None:
            result["meshes"] = from_union([lambda x: from_list(lambda x: to_class(PredictedMesh, x), x), from_none], self.meshes)
        if self.millicomputeunits is not None:
            result["milli_compute_units"] = from_union([from_int, from_none], self.millicomputeunits)
        if self.motions is not None:
            result["motions"] = from_union([lambda x: from_list(lambda x: to_class(Motion, x), x), from_none], self.motions)
        if self.objects is not None:
            result["objects"] = from_union([lambda x: from_list(lambda x: to_class(PredictedObject, x), x), from_none], self.objects)
        if self.offset is not None:
            result["offset"] = from_union([from_int, from_none], self.offset)
        if self.seconds is not None:
            result["seconds"] = from_union([to_float, from_none], self.seconds)
        if self.selected is not None:
            result["selected"] = from_union([from_bool, from_none], self.selected)
        if self.sourceheight is not None:
            result["source_height"] = from_union([from_int, from_none], self.sourceheight)
        if self.sourceid is not None:
            result["source_id"] = from_union([from_str, from_none], self.sourceid)
        if self.sourcewidth is not None:
            result["source_width"] = from_union([from_int, from_none], self.sourcewidth)
        if self.texts is not None:
            result["texts"] = from_union([lambda x: from_list(lambda x: to_class(PredictedText, x), x), from_none], self.texts)
        if self.timestamp is not None:
            result["timestamp"] = from_union([from_int, from_none], self.timestamp)
        if self.tokens is not None:
            result["tokens"] = from_union([lambda x: from_list(lambda x: to_class(PredictedTokens, x), x), from_none], self.tokens)
        if self.trackevents is not None:
            result["track_events"] = from_union([lambda x: from_list(lambda x: to_class(TrackEvent, x), x), from_none], self.trackevents)
        return result


class PredictionMessageType(Enum):
    prediction = "prediction"


@dataclass
class PredictionMessage:
    """A prediction for one processed frame of the source."""

    id: str
    """The id of the source the message belongs to."""

    prediction: Prediction
    type: PredictionMessageType

    @staticmethod
    def from_dict(obj: Any) -> 'PredictionMessage':
        assert isinstance(obj, dict)
        id = from_str(obj["id"])
        assert id is None or 1 <= len(cast(str, obj["id"]))
        prediction = Prediction.from_dict(obj["prediction"])
        type = PredictionMessageType(obj["type"])
        return PredictionMessage(id, prediction, type)

    def to_dict(self) -> dict:
        result: dict = {}
        result["id"] = from_str(self.id)
        result["prediction"] = to_class(Prediction, self.prediction)
        result["type"] = to_enum(PredictionMessageType, self.type)
        return result


class DroppedMessageType(Enum):
    dropped = "dropped"


@dataclass
class DroppedMessage:
    """Live sources only: the pipeline dropped predictions because the client read too slowly."""

    id: str
    """The id of the source the message belongs to."""

    type: DroppedMessageType
    count: int | None = None
    """The number of predictions dropped."""

    @staticmethod
    def from_dict(obj: Any) -> 'DroppedMessage':
        assert isinstance(obj, dict)
        id = from_str(obj["id"])
        assert id is None or 1 <= len(cast(str, obj["id"]))
        type = DroppedMessageType(obj["type"])
        count = from_union([from_int, from_none], obj.get("count"))
        assert count is None or 0 <= count
        return DroppedMessage(id, type, count)

    def to_dict(self) -> dict:
        result: dict = {}
        result["id"] = from_str(self.id)
        result["type"] = to_enum(DroppedMessageType, self.type)
        if self.count is not None:
            result["count"] = from_union([from_int, from_none], self.count)
        return result


class UsageMessageType(Enum):
    usage = "usage"


@dataclass
class UsageMessage:
    """The compute the source's remote calls used so far. Each message carries the total so far."""

    id: str
    """The id of the source the message belongs to."""

    type: UsageMessageType
    milliComputeUnits: int | None = None
    """Milli compute units used so far."""

    @staticmethod
    def from_dict(obj: Any) -> 'UsageMessage':
        assert isinstance(obj, dict)
        id = from_str(obj["id"])
        assert id is None or 1 <= len(cast(str, obj["id"]))
        type = UsageMessageType(obj["type"])
        milliComputeUnits = from_union([from_int, from_none], obj.get("milliComputeUnits"))
        assert milliComputeUnits is None or 0 <= milliComputeUnits
        return UsageMessage(id, type, milliComputeUnits)

    def to_dict(self) -> dict:
        result: dict = {}
        result["id"] = from_str(self.id)
        result["type"] = to_enum(UsageMessageType, self.type)
        if self.milliComputeUnits is not None:
            result["milliComputeUnits"] = from_union([from_int, from_none], self.milliComputeUnits)
        return result


class StatusMessageType(Enum):
    status = "status"


@dataclass
class StatusMessage:
    """What a source waits for, such as a model that is still starting. Sent when it changes."""

    id: str
    """The id of the source the message belongs to."""

    state: str
    """What the source waits for: queued, scaling, warming or processing for a VLM ability. New
    states may come.
    """
    type: StatusMessageType
    ability: str | None = None
    """The ability that waits, when one does."""

    message: str | None = None
    """The same, in words for people."""

    @staticmethod
    def from_dict(obj: Any) -> 'StatusMessage':
        assert isinstance(obj, dict)
        id = from_str(obj["id"])
        assert id is None or 1 <= len(cast(str, obj["id"]))
        state = from_str(obj["state"])
        assert state is None or 1 <= len(cast(str, obj["state"]))
        type = StatusMessageType(obj["type"])
        ability = from_union([from_str, from_none], obj.get("ability"))
        message = from_union([from_str, from_none], obj.get("message"))
        return StatusMessage(id, state, type, ability, message)

    def to_dict(self) -> dict:
        result: dict = {}
        result["id"] = from_str(self.id)
        result["state"] = from_str(self.state)
        result["type"] = to_enum(StatusMessageType, self.type)
        if self.ability is not None:
            result["ability"] = from_union([from_str, from_none], self.ability)
        if self.message is not None:
            result["message"] = from_union([from_str, from_none], self.message)
        return result


class WarningMessageType(Enum):
    warning = "warning"


@dataclass
class WarningMessage:
    """Something about a source that does not stop it, such as an output that drops events or a
    livestream that loses frames.
    """
    id: str
    """The id of the source the message belongs to."""

    type: WarningMessageType
    info: dict[str, Any] | None = None
    """What the warning is about, such as its code and what was measured."""

    message: str | None = None
    """The warning, in words for people."""

    @staticmethod
    def from_dict(obj: Any) -> 'WarningMessage':
        assert isinstance(obj, dict)
        id = from_str(obj["id"])
        assert id is None or 1 <= len(cast(str, obj["id"]))
        type = WarningMessageType(obj["type"])
        info = from_union([lambda x: from_dict(lambda x: x, x), from_none], obj.get("info"))
        message = from_union([from_str, from_none], obj.get("message"))
        return WarningMessage(id, type, info, message)

    def to_dict(self) -> dict:
        result: dict = {}
        result["id"] = from_str(self.id)
        result["type"] = to_enum(WarningMessageType, self.type)
        if self.info is not None:
            result["info"] = from_union([lambda x: from_dict(lambda x: x, x), from_none], self.info)
        if self.message is not None:
            result["message"] = from_union([from_str, from_none], self.message)
        return result


class EndMessageReason(Enum):
    """Why the source ended."""

    eos = "eos"
    error = "error"
    preempted = "preempted"
    stopped = "stopped"


class EndMessageType(Enum):
    end = "end"


@dataclass
class EndMessage:
    """The source ended."""

    id: str
    """The id of the source the message belongs to."""

    reason: EndMessageReason
    """Why the source ended."""

    type: EndMessageType
    droppedFrames: int | None = None
    """Frames the pipeline dropped of a live source to keep up, 0 included. Absent for a source
    that is not live.
    """
    message: str | None = None
    """Text for the reason, when the pipeline gives one."""

    milliComputeUnits: int | None = None
    """Milli compute units the source's remote calls used in all. Absent when none."""

    @staticmethod
    def from_dict(obj: Any) -> 'EndMessage':
        assert isinstance(obj, dict)
        id = from_str(obj["id"])
        assert id is None or 1 <= len(cast(str, obj["id"]))
        reason = EndMessageReason(obj["reason"])
        type = EndMessageType(obj["type"])
        droppedFrames = from_union([from_int, from_none], obj.get("droppedFrames"))
        assert droppedFrames is None or 0 <= droppedFrames
        message = from_union([from_str, from_none], obj.get("message"))
        milliComputeUnits = from_union([from_int, from_none], obj.get("milliComputeUnits"))
        assert milliComputeUnits is None or 0 <= milliComputeUnits
        return EndMessage(id, reason, type, droppedFrames, message, milliComputeUnits)

    def to_dict(self) -> dict:
        result: dict = {}
        result["id"] = from_str(self.id)
        result["reason"] = to_enum(EndMessageReason, self.reason)
        result["type"] = to_enum(EndMessageType, self.type)
        if self.droppedFrames is not None:
            result["droppedFrames"] = from_union([from_int, from_none], self.droppedFrames)
        if self.message is not None:
            result["message"] = from_union([from_str, from_none], self.message)
        if self.milliComputeUnits is not None:
            result["milliComputeUnits"] = from_union([from_int, from_none], self.milliComputeUnits)
        return result


class DoneType(Enum):
    done = "done"


@dataclass
class Done:
    type: DoneType

    @staticmethod
    def from_dict(obj: Any) -> 'Done':
        assert isinstance(obj, dict)
        type = DoneType(obj["type"])
        return Done(type)

    def to_dict(self) -> dict:
        result: dict = {}
        result["type"] = to_enum(DoneType, self.type)
        return result


class PongType(Enum):
    pong = "pong"


@dataclass
class Pong:
    id: str
    type: PongType

    @staticmethod
    def from_dict(obj: Any) -> 'Pong':
        assert isinstance(obj, dict)
        id = from_str(obj["id"])
        assert id is None or 1 <= len(cast(str, obj["id"]))
        type = PongType(obj["type"])
        return Pong(id, type)

    def to_dict(self) -> dict:
        result: dict = {}
        result["id"] = from_str(self.id)
        result["type"] = to_enum(PongType, self.type)
        return result


class ErrorMessageType(Enum):
    error = "error"


@dataclass
class ErrorMessage:
    error: str
    type: ErrorMessageType
    id: str | None = None
    message: str | None = None

    @staticmethod
    def from_dict(obj: Any) -> 'ErrorMessage':
        assert isinstance(obj, dict)
        error = from_str(obj["error"])
        assert error is None or 1 <= len(cast(str, obj["error"]))
        type = ErrorMessageType(obj["type"])
        id = from_union([from_str, from_none], obj.get("id"))
        assert id is None or 1 <= len(cast(str, obj.get("id")))
        message = from_union([from_str, from_none], obj.get("message"))
        return ErrorMessage(error, type, id, message)

    def to_dict(self) -> dict:
        result: dict = {}
        result["error"] = from_str(self.error)
        result["type"] = to_enum(ErrorMessageType, self.type)
        if self.id is not None:
            result["id"] = from_union([from_str, from_none], self.id)
        if self.message is not None:
            result["message"] = from_union([from_str, from_none], self.message)
        return result


@dataclass
class RunResult:
    """One answer of a run, in the same shape for every source."""

    computeUnits: float
    """The compute units used. For a video or a livestream, the total EyePop has reported so
    far, which can lag behind: the first results may show 0, and `end` gives the total EyePop
    reported for the run.
    """
    predictions: list[Prediction]
    error: Any = None
    """Why an item of a list failed. Only in a list, on an item that failed."""

    mediaId: str | None = None
    """The recording the predictions belong to. Only from a source that records. A livestream
    that reconnects starts a new recording, with a new id.
    """
    source: Any = None
    """What was passed in: a photo, a group or `media`, alone or with its options."""

    @staticmethod
    def from_dict(obj: Any) -> 'RunResult':
        assert isinstance(obj, dict)
        computeUnits = from_float(obj["computeUnits"])
        predictions = from_list(Prediction.from_dict, obj["predictions"])
        error = obj.get("error")
        mediaId = from_union([from_str, from_none], obj.get("mediaId"))
        source = obj["source"]
        return RunResult(computeUnits, predictions, error, mediaId, source)

    def to_dict(self) -> dict:
        result: dict = {}
        result["computeUnits"] = to_float(self.computeUnits)
        result["predictions"] = from_list(lambda x: to_class(Prediction, x), self.predictions)
        if self.error is not None:
            result["error"] = self.error
        if self.mediaId is not None:
            result["mediaId"] = from_union([from_str, from_none], self.mediaId)
        result["source"] = self.source
        return result


@dataclass
class RunStatus:
    """What a run waits for, or a warning about it."""

    state: str
    """One of the known states of `statusState`, or one that EyePop adds later."""

    ability: str | None = None
    """The ability that waits, when one does."""

    count: int | None = None
    """For `dropped`: how many predictions EyePop left out."""

    error: Any = None
    """For `retrying`: why the last try failed."""

    info: dict[str, Any] | None = None
    """For `warning`: what the warning is about, as EyePop sent it, such as its code and what
    was measured.
    """
    mediaId: str | None = None
    """For `recording`: the id that reads the recording back."""

    message: str | None = None
    """EyePop's words for the state, when it sent some."""

    retryInMs: float | None = None
    """For `retrying`: how long the SDK waits before the next try."""

    @staticmethod
    def from_dict(obj: Any) -> 'RunStatus':
        assert isinstance(obj, dict)
        state = from_str(obj["state"])
        ability = from_union([from_str, from_none], obj.get("ability"))
        count = from_union([from_int, from_none], obj.get("count"))
        assert count is None or 0 <= count
        error = obj.get("error")
        info = from_union([lambda x: from_dict(lambda x: x, x), from_none], obj.get("info"))
        mediaId = from_union([from_str, from_none], obj.get("mediaId"))
        message = from_union([from_str, from_none], obj.get("message"))
        retryInMs = from_union([from_float, from_none], obj.get("retryInMs"))
        return RunStatus(state, ability, count, error, info, mediaId, message, retryInMs)

    def to_dict(self) -> dict:
        result: dict = {}
        result["state"] = from_str(self.state)
        if self.ability is not None:
            result["ability"] = from_union([from_str, from_none], self.ability)
        if self.count is not None:
            result["count"] = from_union([from_int, from_none], self.count)
        if self.error is not None:
            result["error"] = self.error
        if self.info is not None:
            result["info"] = from_union([lambda x: from_dict(lambda x: x, x), from_none], self.info)
        if self.mediaId is not None:
            result["mediaId"] = from_union([from_str, from_none], self.mediaId)
        if self.message is not None:
            result["message"] = from_union([from_str, from_none], self.message)
        if self.retryInMs is not None:
            result["retryInMs"] = from_union([to_float, from_none], self.retryInMs)
        return result


class RunEndReason(Enum):
    """`eos` when the run reached its end."""

    eos = "eos"
    stopped = "stopped"
    preempted = "preempted"


@dataclass
class RunEnd:
    """How a run ended."""

    computeUnits: float
    """The compute units EyePop reported for the run, or so far after `stop()`. A dropped
    connection can leave out its last few seconds.
    """
    reason: RunEndReason
    """`eos` when the run reached its end."""

    droppedFrames: int | None = None
    """For a livestream: the frames EyePop skipped to keep up, as far as it reported them, over
    every reconnect. Absent when it reported none.
    """

    @staticmethod
    def from_dict(obj: Any) -> 'RunEnd':
        assert isinstance(obj, dict)
        computeUnits = from_float(obj["computeUnits"])
        reason = RunEndReason(obj["reason"])
        droppedFrames = from_union([from_int, from_none], obj.get("droppedFrames"))
        assert droppedFrames is None or 0 <= droppedFrames
        return RunEnd(computeUnits, reason, droppedFrames)

    def to_dict(self) -> dict:
        result: dict = {}
        result["computeUnits"] = to_float(self.computeUnits)
        result["reason"] = to_enum(RunEndReason, self.reason)
        if self.droppedFrames is not None:
            result["droppedFrames"] = from_union([from_int, from_none], self.droppedFrames)
        return result


@dataclass
class Config:
    """Settings for one run or pipeline. Whatever is left out comes from the environment, then
    from the defaults.
    """
    accountUuid: str | None = None
    """The account to use, when the key can use several. Defaults to `EYEPOP_ACCOUNT_UUID`."""

    apiKey: str | None = None
    """Defaults to `EYEPOP_API_KEY`."""

    authUrl: str | None = None
    """Defaults to `EYEPOP_AUTH_URL`, then to the one that matches `pipelineUrl`."""

    jwt: str | None = None
    """Any EyePop JWT, such as a login's. Used instead of the API key."""

    pipelineUrl: str | None = None
    """Defaults to `EYEPOP_URL`, then to production."""

    timeoutMs: float | None = None
    """How long the SDK keeps trying a photo or the start of a video before it gives the last
    error. 15 minutes by default. A livestream keeps trying until it is stopped. One try
    takes at most 3 minutes, or `timeoutMs` if that is shorter, not counting the time a photo
    of a list waits in line or a video file uploads.
    """

    @staticmethod
    def from_dict(obj: Any) -> 'Config':
        assert isinstance(obj, dict)
        accountUuid = from_union([from_str, from_none], obj.get("accountUuid"))
        apiKey = from_union([from_str, from_none], obj.get("apiKey"))
        authUrl = from_union([from_str, from_none], obj.get("authUrl"))
        jwt = from_union([from_str, from_none], obj.get("jwt"))
        pipelineUrl = from_union([from_str, from_none], obj.get("pipelineUrl"))
        timeoutMs = from_union([from_float, from_none], obj.get("timeoutMs"))
        return Config(accountUuid, apiKey, authUrl, jwt, pipelineUrl, timeoutMs)

    def to_dict(self) -> dict:
        result: dict = {}
        if self.accountUuid is not None:
            result["accountUuid"] = from_union([from_str, from_none], self.accountUuid)
        if self.apiKey is not None:
            result["apiKey"] = from_union([from_str, from_none], self.apiKey)
        if self.authUrl is not None:
            result["authUrl"] = from_union([from_str, from_none], self.authUrl)
        if self.jwt is not None:
            result["jwt"] = from_union([from_str, from_none], self.jwt)
        if self.pipelineUrl is not None:
            result["pipelineUrl"] = from_union([from_str, from_none], self.pipelineUrl)
        if self.timeoutMs is not None:
            result["timeoutMs"] = from_union([to_float, from_none], self.timeoutMs)
        return result


class ErrorCode(Enum):
    """The codes a program can act on. The server may add others, so `EyePopError.code` takes
    any string too.
    """
    missingapikey = "missing_api_key"
    unauthorized = "unauthorized"
    forbidden = "forbidden"
    accountrequired = "account_required"
    ratelimited = "rate_limited"
    connectionfailed = "connection_failed"
    timedout = "timed_out"
    unexpectedanswer = "unexpected_answer"
    stopped = "stopped"
    pipelineclosed = "pipeline_closed"
    pathunsupported = "path_unsupported"
    fileunreadable = "file_unreadable"
    invalidrequest = "invalid_request"
    invalidpop = "invalid_pop"
    unsupportedpop = "unsupported_pop"
    abilityunavailable = "ability_unavailable"
    originnotallowed = "origin_not_allowed"
    nocaller = "no_caller"
    toolarge = "too_large"
    unsupportedmediatype = "unsupported_media_type"
    notasingleimage = "not_a_single_image"
    sourcefailed = "source_failed"
    sourcetimeout = "source_timeout"
    uploadstalled = "upload_stalled"
    assetnotfound = "asset_not_found"
    assetnotready = "asset_not_ready"
    assetunsupported = "asset_unsupported"
    assetunavailable = "asset_unavailable"
    datasetrefused = "dataset_refused"
    datasetunavailable = "dataset_unavailable"
    invalidmediaid = "invalid_media_id"
    noaccount = "no_account"
    streamnotfound = "stream_not_found"
    mediaexpired = "media_expired"
    mediagap = "media_gap"
    medianotyetavailable = "media_not_yet_available"
    invalidbbox = "invalid_bbox"
    cliptoolong = "clip_too_long"
    mediacacheunreachable = "media_cache_unreachable"
    mediacachenotconfigured = "media_cache_not_configured"
    extractionfailed = "extraction_failed"
    segmentbusy = "segment_busy"
    diskfull = "disk_full"
    datasetrecordingnotfound = "dataset_recording_not_found"
    datasetnotconfigured = "dataset_not_configured"
    livesourceopen = "live_source_open"
    queuefull = "queue_full"
    overloaded = "overloaded"
    shuttingdown = "shutting_down"
    pipelinestartfailed = "pipeline_start_failed"
    pipelinestopped = "pipeline_stopped"
    internalerror = "internal_error"


class StatusState(Enum):
    """The known states of a run. `retrying`: a try failed, and the SDK tries again.
    `recording`: a source that records started, with the `mediaId` of its recording.
    `warning`: EyePop tells of something that does not stop the run. `dropped`: EyePop left
    out predictions of a livestream that was read too slowly. `queued`, `scaling`, `warming`
    and `processing`: an ability waits for its model. EyePop may add states, so the SDK's
    `Status.state` takes any string too.
    """
    retrying = "retrying"
    recording = "recording"
    dropped = "dropped"
    warning = "warning"
    queued = "queued"
    scaling = "scaling"
    warming = "warming"
    processing = "processing"


@dataclass
class DatasetChunks:
    """The recording's chunks by state. The newest chunks of a running recording are not counted
    yet.
    """
    done: int
    """Uploaded."""

    dropped: int
    """Given up on. `drops` says why."""

    pending: int
    """Waiting to be uploaded, or to be tried again."""

    @staticmethod
    def from_dict(obj: Any) -> 'DatasetChunks':
        assert isinstance(obj, dict)
        done = from_int(obj["done"])
        dropped = from_int(obj["dropped"])
        pending = from_int(obj["pending"])
        return DatasetChunks(done, dropped, pending)

    def to_dict(self) -> dict:
        result: dict = {}
        result["done"] = from_int(self.done)
        result["dropped"] = from_int(self.dropped)
        result["pending"] = from_int(self.pending)
        return result


@dataclass
class DatasetStatus:
    """How the upload of a recording to its dataset is doing."""

    annotate: bool
    """Whether the predictions are attached to the recording as its annotation."""

    assets: int
    """The assets the recording has made in the dataset."""

    bytesUploaded: int
    """The bytes uploaded."""

    chunks: DatasetChunks
    credential: str
    """Whose token uploads the recording: `caller` for your own, `uploader` for EyePop's."""

    datasetUuid: str
    """The UUID of the dataset that keeps the recording."""

    drops: dict[str, int]
    """How many chunks were dropped, by reason, such as `media_expired` or `dataset_refused`.
    Empty when none were.
    """
    lastSeenAt: str
    """When the recording was last seen running, as an ISO 8601 time. Refreshed every few
    minutes.
    """
    lostFlushes: int
    """Stretches of the recording that are uploaded without their predictions, because those
    were lost.
    """
    mediaId: str
    """The recording's id."""

    popName: str
    """The annotation's label is `pop:<popName>`. A short hash of the Pop when the source gave
    no name.
    """
    startedAt: str
    """When the source started, as an ISO 8601 time."""

    coveredNs: int | None = None
    """The timestamp in nanoseconds up to which predictions are written. `null` before any are."""

    endedAt: str | None = None
    """When the source ended, as an ISO 8601 time. `null` while it runs."""

    streamId: str | None = None
    """The source's `streamId`, when it gave one."""

    streamName: str | None = None
    """The source's `streamName`, when it gave one."""

    @staticmethod
    def from_dict(obj: Any) -> 'DatasetStatus':
        assert isinstance(obj, dict)
        annotate = from_bool(obj["annotate"])
        assets = from_int(obj["assets"])
        bytesUploaded = from_int(obj["bytesUploaded"])
        chunks = DatasetChunks.from_dict(obj["chunks"])
        credential = from_str(obj["credential"])
        datasetUuid = from_str(obj["datasetUuid"])
        drops = from_dict(from_int, obj["drops"])
        lastSeenAt = from_str(obj["lastSeenAt"])
        lostFlushes = from_int(obj["lostFlushes"])
        mediaId = from_str(obj["mediaId"])
        popName = from_str(obj["popName"])
        startedAt = from_str(obj["startedAt"])
        coveredNs = from_union([from_int, from_none], obj["coveredNs"])
        endedAt = from_union([from_none, from_str], obj["endedAt"])
        streamId = from_union([from_str, from_none], obj.get("streamId"))
        streamName = from_union([from_str, from_none], obj.get("streamName"))
        return DatasetStatus(annotate, assets, bytesUploaded, chunks, credential, datasetUuid, drops, lastSeenAt, lostFlushes, mediaId, popName, startedAt, coveredNs, endedAt, streamId, streamName)

    def to_dict(self) -> dict:
        result: dict = {}
        result["annotate"] = from_bool(self.annotate)
        result["assets"] = from_int(self.assets)
        result["bytesUploaded"] = from_int(self.bytesUploaded)
        result["chunks"] = to_class(DatasetChunks, self.chunks)
        result["credential"] = from_str(self.credential)
        result["datasetUuid"] = from_str(self.datasetUuid)
        result["drops"] = from_dict(from_int, self.drops)
        result["lastSeenAt"] = from_str(self.lastSeenAt)
        result["lostFlushes"] = from_int(self.lostFlushes)
        result["mediaId"] = from_str(self.mediaId)
        result["popName"] = from_str(self.popName)
        result["startedAt"] = from_str(self.startedAt)
        result["coveredNs"] = from_union([from_int, from_none], self.coveredNs)
        result["endedAt"] = from_union([from_none, from_str], self.endedAt)
        if self.streamId is not None:
            result["streamId"] = from_union([from_str, from_none], self.streamId)
        if self.streamName is not None:
            result["streamName"] = from_union([from_str, from_none], self.streamName)
        return result


def Commandfromdict(s: Any) -> SetPop | Ping | SetSource | Uploaded | StopSource | GetGraph | Quit:
    return from_tagged_union("type", {"setPop": SetPop.from_dict, "ping": Ping.from_dict, "setSource": SetSource.from_dict, "uploaded": Uploaded.from_dict, "stopSource": StopSource.from_dict, "getGraph": GetGraph.from_dict, "quit": Quit.from_dict}, s)


def Commandtodict(x: SetPop | Ping | SetSource | Uploaded | StopSource | GetGraph | Quit) -> Any:
    return from_union([lambda x: to_class(SetPop, x), lambda x: to_class(Ping, x), lambda x: to_class(SetSource, x), lambda x: to_class(Uploaded, x), lambda x: to_class(StopSource, x), lambda x: to_class(GetGraph, x), lambda x: to_class(Quit, x)], x)


def Messagefromdict(s: Any) -> CommandResult | Send | Credit | StartMessage | PredictionMessage | DroppedMessage | UsageMessage | StatusMessage | WarningMessage | EndMessage | Done | Pong | ErrorMessage:
    return from_tagged_union("type", {"result": CommandResult.from_dict, "send": Send.from_dict, "credit": Credit.from_dict, "start": StartMessage.from_dict, "prediction": PredictionMessage.from_dict, "dropped": DroppedMessage.from_dict, "usage": UsageMessage.from_dict, "status": StatusMessage.from_dict, "warning": WarningMessage.from_dict, "end": EndMessage.from_dict, "done": Done.from_dict, "pong": Pong.from_dict, "error": ErrorMessage.from_dict}, s)


def Messagetodict(x: CommandResult | Send | Credit | StartMessage | PredictionMessage | DroppedMessage | UsageMessage | StatusMessage | WarningMessage | EndMessage | Done | Pong | ErrorMessage) -> Any:
    return from_union([lambda x: to_class(CommandResult, x), lambda x: to_class(Send, x), lambda x: to_class(Credit, x), lambda x: to_class(StartMessage, x), lambda x: to_class(PredictionMessage, x), lambda x: to_class(DroppedMessage, x), lambda x: to_class(UsageMessage, x), lambda x: to_class(StatusMessage, x), lambda x: to_class(WarningMessage, x), lambda x: to_class(EndMessage, x), lambda x: to_class(Done, x), lambda x: to_class(Pong, x), lambda x: to_class(ErrorMessage, x)], x)


def RunResultfromdict(s: Any) -> RunResult:
    return RunResult.from_dict(s)


def RunResulttodict(x: RunResult) -> Any:
    return to_class(RunResult, x)


def RunStatusfromdict(s: Any) -> RunStatus:
    return RunStatus.from_dict(s)


def RunStatustodict(x: RunStatus) -> Any:
    return to_class(RunStatus, x)


def RunEndfromdict(s: Any) -> RunEnd:
    return RunEnd.from_dict(s)


def RunEndtodict(x: RunEnd) -> Any:
    return to_class(RunEnd, x)


def Configfromdict(s: Any) -> Config:
    return Config.from_dict(s)


def Configtodict(x: Config) -> Any:
    return to_class(Config, x)


def ErrorCodefromdict(s: Any) -> ErrorCode:
    return ErrorCode(s)


def ErrorCodetodict(x: ErrorCode) -> Any:
    return to_enum(ErrorCode, x)


def StatusStatefromdict(s: Any) -> StatusState:
    return StatusState(s)


def StatusStatetodict(x: StatusState) -> Any:
    return to_enum(StatusState, x)


def DatasetStatusfromdict(s: Any) -> DatasetStatus:
    return DatasetStatus.from_dict(s)


def DatasetStatustodict(x: DatasetStatus) -> Any:
    return to_class(DatasetStatus, x)

# Generated by https://quicktype.io
