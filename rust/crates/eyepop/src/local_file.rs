use std::io;
use std::path::{Path, PathBuf};
use std::sync::Arc;

use bytes::Bytes;

use crate::http::BoxFuture;
use crate::photo::Image;
use crate::{Error, ErrorCode};

const FILE_SCHEME: &str = "file://";

pub(crate) type ReadFile = Arc<dyn Fn(PathBuf) -> BoxFuture<io::Result<Vec<u8>>> + Send + Sync>;

pub(crate) async fn bytes_of(image: &Image, read_file: &ReadFile) -> Result<Bytes, Error> {
    match image {
        Image::Bytes(bytes) => {
            let shared_bytes = bytes.clone();
            Ok(shared_bytes)
        }
        Image::File(written_path) => {
            let path = without_file_scheme(written_path);
            let file_bytes = read_file(path).await.map_err(unreadable)?;
            let shared_bytes = Bytes::from(file_bytes);
            Ok(shared_bytes)
        }
    }
}

fn without_file_scheme(written_path: &Path) -> PathBuf {
    let path = written_path.to_str().and_then(after_file_scheme);
    let as_written = || written_path.to_owned();
    path.map_or_else(as_written, PathBuf::from)
}

fn after_file_scheme(written: &str) -> Option<&str> {
    let scheme_length = FILE_SCHEME.len();
    let (scheme, path) = written.split_at_checked(scheme_length)?;
    scheme.eq_ignore_ascii_case(FILE_SCHEME).then_some(path)
}

fn unreadable(cause: io::Error) -> Error {
    let message = cause.to_string();
    Error::new(ErrorCode::FileUnreadable, message).caused_by(cause)
}
