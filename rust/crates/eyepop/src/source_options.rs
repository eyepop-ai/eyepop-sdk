use crate::protocol::{
    Camera, ComponentParams, Dataset, Output, RecordingQuality, Roi, SetSourceEvent, SetSourceMode,
    TargetResolution, VideoMode,
};

/// Options for one source, sent as set. An unset one takes the Pop's default, else EyePop's.
#[derive(Debug, Clone, Default)]
pub struct SourceOptions {
    pub params: Option<Vec<ComponentParams>>,
    /// How often a video is processed: `1/2` is one frame every two seconds.
    pub fps: Option<String>,
    pub roi: Option<Roi>,
    pub camera: Option<Camera>,
    /// Whether the source is a livestream, over what its address says.
    pub live: Option<bool>,
    pub mode: Option<SetSourceMode>,
    pub real_time: Option<bool>,
    pub paced: Option<bool>,
    pub video_mode: Option<VideoMode>,
    pub target_resolution: Option<TargetResolution>,
    pub motion_detect: Option<bool>,
    pub motion_sensitivity: Option<f64>,
    pub motion_threshold: Option<f64>,
    pub motion_gap: Option<i32>,
    pub motion_grid_x: Option<i32>,
    pub motion_grid_y: Option<i32>,
    pub outputs: Option<Vec<Output>>,
    pub events: Option<Vec<SetSourceEvent>>,
    pub dataset: Option<Dataset>,
    pub media_cache_seconds: Option<i64>,
    pub media_cache_reencode: Option<bool>,
    pub recording_quality: Option<RecordingQuality>,
    pub record_motion_only: Option<bool>,
    pub motion_pre_roll: Option<f64>,
    pub motion_post_roll: Option<f64>,
}
