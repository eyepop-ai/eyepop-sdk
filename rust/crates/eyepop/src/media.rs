use std::collections::HashMap;
use std::fmt;

use crate::SourceOptions;
use crate::protocol::Command;

/// A video or a livestream.
#[derive(Clone)]
pub struct Media {
    pub(crate) address: String,
    pub options: SourceOptions,
}

impl fmt::Debug for Media {
    fn fmt(&self, formatter: &mut fmt::Formatter) -> fmt::Result {
        let address = without_user_info(&self.address);
        let options = without_webhook_secrets(&self.options);
        formatter
            .debug_struct("Media")
            .field("address", &address)
            .field("options", &options)
            .finish()
    }
}

impl Media {
    pub fn url(address: impl Into<String>) -> Self {
        Self {
            address: address.into(),
            options: SourceOptions::default(),
        }
    }

    /// Whether the address is the path of a file, as a string without a scheme is. One letter
    /// before a colon is a Windows drive.
    pub(crate) fn is_path(&self) -> bool {
        match scheme_of(&self.address) {
            Some(scheme) => scheme.len() < 2 || scheme.eq_ignore_ascii_case("file"),
            None => true,
        }
    }

    pub(crate) fn is_livestream(&self) -> bool {
        let has_a_livestream_scheme = || {
            let scheme = scheme_of(&self.address).unwrap_or_default();
            ["rtsp", "rtsps", "rtmp", "rtmps"]
                .iter()
                .any(|live| scheme.eq_ignore_ascii_case(live))
        };
        self.options.live.unwrap_or_else(has_a_livestream_scheme)
    }

    pub(crate) fn set_source(&self, id: &str) -> Command {
        let SourceOptions {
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
        } = self.options.clone();
        Command::SetSource {
            id: id.to_owned(),
            url: Some(self.address.clone()),
            asset_uuid: None,
            group: None,
            upload: None,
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
}

fn without_webhook_secrets(options: &SourceOptions) -> SourceOptions {
    let mut shown = options.clone();
    for output in shown.outputs.iter_mut().flatten() {
        output.webhook.url = without_user_info(&output.webhook.url);
        let header_values = output
            .webhook
            .headers
            .iter_mut()
            .flat_map(HashMap::values_mut);
        header_values.for_each(|value| *value = "***".to_owned());
    }
    shown
}

/// A camera's password may hold any character unescaped, so all up to the last `@` is taken
/// for the user info.
fn without_user_info(address: &str) -> String {
    let Some((up_to_the_host, from_the_host)) = address.rsplit_once('@') else {
        return address.to_owned();
    };
    match up_to_the_host.split_once("://") {
        Some((scheme, _)) => format!("{scheme}://***@{from_the_host}"),
        None => format!("***@{from_the_host}"),
    }
}

fn scheme_of(address: &str) -> Option<&str> {
    let (scheme, _) = address.split_once(':')?;
    let is_of_a_scheme = |letter: char| letter.is_ascii_alphanumeric() || "+.-".contains(letter);
    let starts_with_a_letter = scheme.starts_with(|first: char| first.is_ascii_alphabetic());
    (starts_with_a_letter && scheme.chars().all(is_of_a_scheme)).then_some(scheme)
}

#[cfg(test)]
mod tests {
    use serde::Deserialize;
    use serde_json::json;

    use super::Media;
    use crate::protocol::Output;

    #[test]
    fn a_path_is_a_string_without_a_scheme_a_drive_or_a_file_url() {
        let written = [
            "clip.mp4",
            "./a:b.mp4",
            r"C:\videos\clip.mov",
            "FILE:///clip.mp4",
            "https://example.com/clip.mp4",
            "rtsp://front-door",
        ];
        let is_path = |address| Media::url(address).is_path();

        let paths = written.map(is_path);

        assert_eq!(paths, [true, true, true, true, false, false]);
    }

    #[test]
    fn a_printed_media_never_shows_the_user_info_of_its_address() {
        let addresses = [
            "rtsp://admin:hunter2@camera/stream",
            "rtsp://admin:hunter2/@#?@camera/stream",
            "admin:hunter2@camera/stream",
        ];
        let printed = |address| format!("{:?}", Media::url(address));

        let shown = addresses.map(printed);

        for text in shown {
            assert!(!text.contains("hunter2"), "{text}");
            assert!(!text.contains("admin"), "{text}");
            assert!(text.contains("camera/stream"), "{text}");
        }
    }

    #[test]
    fn a_printed_media_never_shows_the_secrets_of_its_webhooks() {
        let webhook = json!({
            "url": "https://admin:hunter2@example.com/hook",
            "headers": { "Authorization": "Bearer swordfish" }
        });
        let output = json!({ "name": "alerts", "type": "webhook", "webhook": webhook });
        let output = Output::deserialize(output).unwrap();
        let mut media = Media::url("rtsp://camera");
        media.options.outputs = Some(vec![output]);

        let printed = format!("{media:?}");

        assert!(!printed.contains("hunter2"), "{printed}");
        assert!(!printed.contains("swordfish"), "{printed}");
        assert!(printed.contains("Authorization"), "{printed}");
    }

    #[test]
    fn a_livestream_is_told_by_its_scheme_or_the_live_option() {
        let told = [
            ("rtsp://front-door", None, true),
            ("RTMPS://front-door", None, true),
            ("https://example.com/clip.mp4", None, false),
            ("https://example.com/camera", Some(true), true),
            ("rtsp://front-door", Some(false), false),
        ];
        let is_livestream = |(address, live, _): (&str, Option<bool>, bool)| {
            let mut media = Media::url(address);
            media.options.live = live;
            media.is_livestream()
        };

        let livestreams = told.map(is_livestream);

        let expected = told.map(|(_, _, livestream)| livestream);
        assert_eq!(livestreams, expected);
    }
}
