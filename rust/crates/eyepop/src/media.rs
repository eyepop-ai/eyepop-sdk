use std::collections::HashMap;
use std::fmt;
use std::path::{Path, PathBuf};
use std::sync::{Arc, Mutex, PoisonError};

use tokio::io::AsyncRead;

use crate::SourceOptions;
use crate::local_file::{ByteStream, UNTYPED_VIDEO, content_type_of, path_of};
use crate::protocol::{Command, SetSourceUpload};

/// A video or a livestream.
#[derive(Clone)]
pub struct Media {
    pub(crate) origin: Origin,
    pub options: SourceOptions,
}

impl fmt::Debug for Media {
    fn fmt(&self, formatter: &mut fmt::Formatter) -> fmt::Result {
        let origin = match &self.origin {
            Origin::Address(address) => without_user_info(address),
            Origin::File(path) => {
                let written = path.to_string_lossy();
                without_user_info(&written)
            }
            Origin::Reader(_) => "reader".to_owned(),
        };
        let options = without_webhook_secrets(&self.options);
        formatter
            .debug_struct("Media")
            .field("origin", &origin)
            .field("options", &options)
            .finish()
    }
}

#[derive(Clone)]
pub(crate) enum Origin {
    Address(String),
    File(PathBuf),
    Reader(AppReader),
}

/// The reader an app gave, which the first run takes.
#[derive(Clone)]
pub(crate) struct AppReader(Arc<Mutex<Option<ByteStream>>>);

impl AppReader {
    pub(crate) fn take(&self) -> Option<ByteStream> {
        let mut stream = self.0.lock().unwrap_or_else(PoisonError::into_inner);
        stream.take()
    }
}

impl Media {
    /// A string without a scheme is the path of a file.
    pub fn url(address: impl Into<String>) -> Self {
        let written = address.into();
        if is_path(&written) {
            return Self::file(written);
        }
        Self::of(Origin::Address(written))
    }

    pub fn file(path: impl Into<PathBuf>) -> Self {
        let owned_path = path.into();
        Self::of(Origin::File(owned_path))
    }

    pub fn reader(reader: impl AsyncRead + Send + 'static) -> Self {
        let stream: ByteStream = Box::pin(reader);
        let shared_stream = Arc::new(Mutex::new(Some(stream)));
        Self::of(Origin::Reader(AppReader(shared_stream)))
    }

    pub(crate) fn path_or_address(path: &Path) -> Self {
        match path.to_str() {
            Some(written) => Self::url(written),
            None => Self::file(path),
        }
    }

    fn of(origin: Origin) -> Self {
        Self {
            origin,
            options: SourceOptions::default(),
        }
    }

    pub(crate) fn is_livestream(&self) -> bool {
        let has_a_livestream_scheme = || {
            let Origin::Address(address) = &self.origin else {
                return false;
            };
            let scheme = scheme_of(address).unwrap_or_default();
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
        let (url, content_type) = match &self.origin {
            Origin::Address(address) => (Some(address.clone()), None),
            Origin::File(written_path) => {
                let path = path_of(written_path);
                (None, Some(content_type_of(&path)))
            }
            Origin::Reader(_) => (None, Some(UNTYPED_VIDEO)),
        };
        let upload = content_type.map(|content_type| SetSourceUpload {
            content_type: content_type.to_owned(),
        });
        Command::SetSource {
            id: id.to_owned(),
            url,
            asset_uuid: None,
            group: None,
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

/// Whether the string is the path of a file, as one without a scheme is. One letter before a colon
/// is a Windows drive.
fn is_path(written: &str) -> bool {
    match scheme_of(written) {
        Some(scheme) => scheme.len() < 2 || scheme.eq_ignore_ascii_case("file"),
        None => true,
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

    use super::{Media, is_path};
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
