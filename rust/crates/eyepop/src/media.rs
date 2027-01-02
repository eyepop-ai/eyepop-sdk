use crate::SourceOptions;
use crate::protocol::Command;

/// A video or a livestream.
#[derive(Debug, Clone)]
pub struct Media {
    pub(crate) address: String,
    pub options: SourceOptions,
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

fn scheme_of(address: &str) -> Option<&str> {
    let (scheme, _) = address.split_once(':')?;
    let is_of_a_scheme = |letter: char| letter.is_ascii_alphanumeric() || "+.-".contains(letter);
    let starts_with_a_letter = scheme.starts_with(|first: char| first.is_ascii_alphabetic());
    (starts_with_a_letter && scheme.chars().all(is_of_a_scheme)).then_some(scheme)
}

#[cfg(test)]
mod tests {
    use super::Media;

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
