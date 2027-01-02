use std::collections::HashMap;
use std::fmt;

use reqwest::Url;

use crate::protocol::{
    Camera, Command, ComponentParams, Dataset, GroupMember, Output, RecordingQuality, Roi,
    SetSourceEvent, SetSourceMode, SetSourceUpload, TargetResolution, VideoMode,
};

/// Options for one source, sent as set. An unset one takes the Pop's default, else EyePop's.
#[derive(Clone, Default)]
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

/// What a `setSource` says of where its source comes from: one of these.
#[derive(Default)]
pub(crate) struct SetSourceOrigin {
    pub(crate) url: Option<String>,
    pub(crate) asset_uuid: Option<String>,
    pub(crate) group: Option<Vec<GroupMember>>,
    pub(crate) upload: Option<SetSourceUpload>,
}

impl SourceOptions {
    pub(crate) fn set_source(&self, id: &str, origin: SetSourceOrigin) -> Command {
        let Self {
            params,
            fps,
            roi,
            camera,
            live,
            mode,
            real_time,
            paced,
            video_mode,
            target_resolution,
            motion_detect,
            motion_sensitivity,
            motion_threshold,
            motion_gap,
            motion_grid_x,
            motion_grid_y,
            outputs,
            events,
            dataset,
            media_cache_seconds,
            media_cache_reencode,
            recording_quality,
            record_motion_only,
            motion_pre_roll,
            motion_post_roll,
        } = self.clone();
        let SetSourceOrigin {
            url,
            asset_uuid,
            group,
            upload,
        } = origin;
        Command::SetSource {
            id: id.to_owned(),
            url,
            asset_uuid,
            group,
            upload,
            params,
            fps,
            roi,
            camera,
            live,
            mode,
            real_time,
            paced,
            video_mode,
            target_resolution,
            motion_detect,
            motion_sensitivity,
            motion_threshold,
            motion_gap,
            motion_grid_x,
            motion_grid_y,
            outputs,
            events,
            dataset,
            media_cache_seconds,
            media_cache_reencode,
            recording_quality,
            record_motion_only,
            motion_pre_roll,
            motion_post_roll,
        }
    }

    pub(crate) fn records(&self) -> bool {
        let is_cached = self.media_cache_seconds.is_some_and(|seconds| seconds != 0);
        is_cached || self.dataset.is_some()
    }
}

impl fmt::Debug for SourceOptions {
    fn fmt(&self, formatter: &mut fmt::Formatter) -> fmt::Result {
        let Self {
            params,
            fps,
            roi,
            camera,
            live,
            mode,
            real_time,
            paced,
            video_mode,
            target_resolution,
            motion_detect,
            motion_sensitivity,
            motion_threshold,
            motion_gap,
            motion_grid_x,
            motion_grid_y,
            outputs,
            events,
            dataset,
            media_cache_seconds,
            media_cache_reencode,
            recording_quality,
            record_motion_only,
            motion_pre_roll,
            motion_post_roll,
        } = self;
        let shown_outputs = outputs.as_ref().map(|outputs| {
            outputs
                .iter()
                .map(without_webhook_secrets)
                .collect::<Vec<_>>()
        });
        formatter
            .debug_struct("SourceOptions")
            .field("params", params)
            .field("fps", fps)
            .field("roi", roi)
            .field("camera", camera)
            .field("live", live)
            .field("mode", mode)
            .field("real_time", real_time)
            .field("paced", paced)
            .field("video_mode", video_mode)
            .field("target_resolution", target_resolution)
            .field("motion_detect", motion_detect)
            .field("motion_sensitivity", motion_sensitivity)
            .field("motion_threshold", motion_threshold)
            .field("motion_gap", motion_gap)
            .field("motion_grid_x", motion_grid_x)
            .field("motion_grid_y", motion_grid_y)
            .field("outputs", &shown_outputs)
            .field("events", events)
            .field("dataset", dataset)
            .field("media_cache_seconds", media_cache_seconds)
            .field("media_cache_reencode", media_cache_reencode)
            .field("recording_quality", recording_quality)
            .field("record_motion_only", record_motion_only)
            .field("motion_pre_roll", motion_pre_roll)
            .field("motion_post_roll", motion_post_roll)
            .finish()
    }
}

/// A webhook's secret may be in its headers, its path or its query.
fn without_webhook_secrets(output: &Output) -> Output {
    let mut shown = output.clone();
    let address = Url::parse(&shown.webhook.url).ok();
    let scheme_and_host = address.as_ref().and_then(|address| {
        let host = address.host_str()?;
        Some(format!("{}://{host}", address.scheme()))
    });
    shown.webhook.url = scheme_and_host.unwrap_or_else(|| "***".to_owned());
    let header_values = shown
        .webhook
        .headers
        .iter_mut()
        .flat_map(HashMap::values_mut);
    header_values.for_each(|value| *value = "***".to_owned());
    shown
}

#[cfg(test)]
mod tests {
    use serde::Deserialize;
    use serde_json::json;

    use super::SourceOptions;
    use crate::protocol::Output;

    #[test]
    fn printed_options_show_a_webhook_only_as_its_scheme_and_host() {
        let webhook = json!({
            "url": "https://admin:hunter2@example.com/hook/T0PSECRET?signature=abc123",
            "headers": { "Authorization": "Bearer swordfish" }
        });
        let output = json!({ "name": "alerts", "type": "webhook", "webhook": webhook });
        let output = Output::deserialize(output).unwrap();
        let options = SourceOptions {
            outputs: Some(vec![output]),
            ..SourceOptions::default()
        };

        let printed = format!("{options:?}");

        for secret in ["admin", "hunter2", "T0PSECRET", "abc123", "swordfish"] {
            assert!(!printed.contains(secret), "{printed}");
        }
        assert!(printed.contains("https://example.com\""), "{printed}");
        assert!(printed.contains("Authorization"), "{printed}");
    }
}
