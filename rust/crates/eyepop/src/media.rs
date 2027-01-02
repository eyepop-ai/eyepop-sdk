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
        let address = match &self.origin {
            Origin::Address(address) => without_user_info_and_query(address),
            Origin::File(path) => {
                let written = path.to_string_lossy();
                without_user_info_and_query(&written)
            }
            Origin::Reader(_) => "reader".to_owned(),
        };
        formatter
            .debug_struct("Media")
            .field("address", &address)
            .field("options", &self.options)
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

fn without_user_info_and_query(address: &str) -> String {
    let (scheme, after_the_scheme) = match address.split_once("://") {
        Some((scheme, rest)) => (format!("{scheme}://"), rest),
        None => (String::new(), address),
    };
    let before_the_query = |text: &str| {
        let query_starts = text.find(['?', '#']).unwrap_or(text.len());
        text[..query_starts].to_owned()
    };
    // A camera's password may hold any character unescaped, so all up to the last `@` is taken
    // for the user info. After a `?` or `#`, that `@` may as well be the query's, and what
    // follows it a secret.
    match after_the_scheme.rsplit_once('@') {
        None => scheme + &before_the_query(after_the_scheme),
        Some((user_info, _)) if user_info.contains(['?', '#']) => scheme + "***",
        Some((_, from_the_host)) => scheme + "***@" + &before_the_query(from_the_host),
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
    use super::{Media, is_path};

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

    fn printed(address: &str) -> String {
        format!("{:?}", Media::url(address))
    }

    #[test]
    fn a_printed_media_never_shows_the_user_info_of_its_address() {
        let addresses = [
            "rtsp://admin:hunter2@camera/stream",
            "admin:hunter2@camera/stream",
        ];

        let shown = addresses.map(printed);

        for text in shown {
            assert!(!text.contains("hunter2"), "{text}");
            assert!(!text.contains("admin"), "{text}");
            assert!(text.contains("camera/stream"), "{text}");
        }
    }

    #[test]
    fn a_printed_media_never_shows_the_query_of_its_address() {
        let address = "https://example.com/clip.mp4?user=admin&password=hunter2#swordfish";

        let text = printed(address);

        assert!(text.contains("https://example.com/clip.mp4\""), "{text}");
    }

    // Unescaped, a `?` may belong to a password and an `@` to a query, and nothing tells which.
    #[test]
    fn a_printed_media_shows_no_part_of_an_address_that_can_be_read_two_ways() {
        let addresses = [
            "rtsp://admin:hunter2/@#?@camera/stream",
            "https://example.com/clip.mp4?token=abc@hunter2",
        ];

        let shown = addresses.map(printed);

        for text in shown {
            assert!(!text.contains("hunter2"), "{text}");
        }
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
