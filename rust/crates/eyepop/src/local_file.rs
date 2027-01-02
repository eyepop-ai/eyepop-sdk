use std::io;
use std::path::{Path, PathBuf};
use std::pin::Pin;
use std::sync::Arc;

use bytes::Bytes;
use tokio::io::{AsyncRead, AsyncReadExt};

use crate::http::BoxFuture;
use crate::photo::Image;
use crate::{Error, ErrorCode};

const FILE_SCHEME: &str = "file://";
pub(crate) const UNTYPED_VIDEO: &str = "video/*";

pub(crate) type ByteStream = Pin<Box<dyn AsyncRead + Send>>;

pub(crate) type OpenFile = Arc<dyn Fn(PathBuf) -> BoxFuture<io::Result<ByteStream>> + Send + Sync>;

pub(crate) async fn bytes_of(image: &Image, open_file: &OpenFile) -> Result<Bytes, Error> {
    match image {
        Image::Bytes(bytes) => {
            let shared_bytes = bytes.clone();
            Ok(shared_bytes)
        }
        Image::File(written_path) => {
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

/// The path to open, which is the written one without `file://`.
pub(crate) fn path_of(written_path: &Path) -> PathBuf {
    let path = written_path.to_str().and_then(after_file_scheme);
    let as_written = || written_path.to_owned();
    path.map_or_else(as_written, PathBuf::from)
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

#[cfg(test)]
mod tests {
    use std::path::Path;

    use super::content_type_of;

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
