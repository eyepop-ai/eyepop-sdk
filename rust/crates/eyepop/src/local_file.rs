use std::io;
use std::path::{Path, PathBuf};
use std::pin::Pin;
use std::sync::Arc;

use bytes::Bytes;
use reqwest::Url;
use tokio::io::{AsyncRead, AsyncReadExt};

use crate::http::BoxFuture;
use crate::photo::LocalImage;
use crate::{Error, ErrorCode};

const FILE_SCHEME: &str = "file://";
pub(crate) const UNTYPED_VIDEO: &str = "video/*";

pub(crate) type ByteStream = Pin<Box<dyn AsyncRead + Send>>;

pub(crate) type OpenFile = Arc<dyn Fn(PathBuf) -> BoxFuture<io::Result<ByteStream>> + Send + Sync>;

pub(crate) async fn bytes_of(image: &LocalImage, open_file: &OpenFile) -> Result<Bytes, Error> {
    match image {
        LocalImage::Bytes(bytes) => {
            let shared_bytes = bytes.clone();
            Ok(shared_bytes)
        }
        LocalImage::File(written_path) => {
            let path = path_of(written_path);
            let mut file = open_file(path).await.map_err(unreadable)?;
            let mut file_bytes = Vec::new();
            file.read_to_end(&mut file_bytes)
                .await
                .map_err(unreadable)?;
            let shared_bytes = Bytes::from(file_bytes);
            Ok(shared_bytes)
        }
    }
}

/// The path to open. `file://` is taken off, and a URL that names this machine is read as a URL,
/// so `%20` is a space.
pub(crate) fn path_of(written_path: &Path) -> PathBuf {
    let Some(written) = written_path.to_str() else {
        return written_path.to_owned();
    };
    let Some(after_scheme) = after_file_scheme(written) else {
        return written_path.to_owned();
    };
    let url = is_local(after_scheme).then(|| Url::parse(written).ok());
    let url_path = url.flatten().and_then(|url| url.to_file_path().ok());
    url_path.unwrap_or_else(|| PathBuf::from(after_scheme))
}

pub(crate) fn content_type_of(path: &Path) -> &'static str {
    let extension = path.extension().and_then(|extension| extension.to_str());
    let lowercase_extension = extension.unwrap_or_default().to_ascii_lowercase();
    match lowercase_extension.as_str() {
        "jpg" | "jpeg" => "image/jpeg",
        "png" => "image/png",
        "webp" => "image/webp",
        "gif" => "image/gif",
        "bmp" => "image/bmp",
        "tif" | "tiff" => "image/tiff",
        "heic" => "image/heic",
        "heif" => "image/heif",
        "avif" => "image/avif",
        "mp4" => "video/mp4",
        "m4v" => "video/x-m4v",
        "mov" => "video/quicktime",
        "mkv" => "video/x-matroska",
        "webm" => "video/webm",
        "avi" => "video/x-msvideo",
        "ts" => "video/mp2t",
        "mpg" | "mpeg" => "video/mpeg",
        "3gp" => "video/3gpp",
        "flv" => "video/x-flv",
        _ => UNTYPED_VIDEO,
    }
}

pub(crate) fn unreadable(cause: io::Error) -> Error {
    let message = cause.to_string();
    Error::new(ErrorCode::FileUnreadable, message).caused_by(cause)
}

fn after_file_scheme(written: &str) -> Option<&str> {
    let scheme_length = FILE_SCHEME.len();
    let (scheme, path) = written.split_at_checked(scheme_length)?;
    scheme.eq_ignore_ascii_case(FILE_SCHEME).then_some(path)
}

/// Whether the URL names this machine: by no host, or by `localhost`.
fn is_local(after_scheme: &str) -> bool {
    let host = after_scheme.split_once('/').map(|(host, _)| host);
    host.is_some_and(|host| host.is_empty() || host.eq_ignore_ascii_case("localhost"))
}

#[cfg(test)]
mod tests {
    use std::path::Path;

    use super::{content_type_of, path_of};

    fn assert_paths_of<const COUNT: usize>(cases: [(&str, &str); COUNT]) {
        let paths = cases.map(|(written, _)| path_of(Path::new(written)));

        let expected = cases.map(|(_, path)| Path::new(path));
        assert_eq!(paths, expected);
    }

    #[test]
    fn a_file_url_without_a_host_is_only_taken_off() {
        assert_paths_of([
            ("file://clip.webm", "clip.webm"),
            ("videos/my%20clip.mov", "videos/my%20clip.mov"),
        ]);
    }

    #[cfg(not(windows))]
    #[test]
    fn a_local_file_url_names_the_path_to_open() {
        assert_paths_of([
            ("file:///videos/clip.mov", "/videos/clip.mov"),
            ("FILE:///videos/my%20clip.mov", "/videos/my clip.mov"),
            (
                "file://LocalHost/videos/my%20clip.mov",
                "/videos/my clip.mov",
            ),
            ("file:///C:/videos/clip.mp4", "/C:/videos/clip.mp4"),
        ]);
    }

    #[cfg(windows)]
    #[test]
    fn a_local_file_url_names_the_path_to_open() {
        assert_paths_of([
            ("file:///C:/videos/clip.mp4", r"C:\videos\clip.mp4"),
            ("FILE:///C:/videos/my%20clip.mov", r"C:\videos\my clip.mov"),
            ("file://LocalHost/C:/videos/clip.mp4", r"C:\videos\clip.mp4"),
        ]);
    }

    #[test]
    fn a_path_has_the_type_of_its_extension() {
        let paths = [
            "clip.MP4",
            "/videos/clip.mov",
            "dog.jpeg",
            "videos.mp4/clip",
            "clip.unknown",
        ];

        let content_types = paths.map(|path| content_type_of(Path::new(path)));

        let expected = [
            "video/mp4",
            "video/quicktime",
            "image/jpeg",
            "video/*",
            "video/*",
        ];
        assert_eq!(content_types, expected);
    }
}
