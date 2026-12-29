use std::io;
use std::path::{Path, PathBuf};
use std::sync::Arc;

use bytes::Bytes;

use crate::http::BoxFuture;
use crate::photo::Image;
use crate::{Error, ErrorCode};

pub(crate) type ReadFile = Arc<dyn Fn(PathBuf) -> BoxFuture<io::Result<Vec<u8>>> + Send + Sync>;

pub(crate) async fn bytes_of(image: &Image, read_file: &ReadFile) -> Result<Bytes, Error> {
    match image {
        Image::Bytes(bytes) => Ok(bytes.clone()),
        Image::File(written_path) => {
            let path = without_file_scheme(written_path);
            let file_bytes = read_file(path).await.map_err(unreadable)?;
            Ok(Bytes::from(file_bytes))
        }
    }
}

fn without_file_scheme(written_path: &Path) -> PathBuf {
    let path = written_path.to_str().and_then(|text| {
        let (scheme, path) = text.split_at_checked("file://".len())?;
        scheme.eq_ignore_ascii_case("file://").then_some(path)
    });
    path.map_or_else(|| written_path.to_owned(), PathBuf::from)
}

fn unreadable(cause: io::Error) -> Error {
    let message = cause.to_string();
    Error::new(ErrorCode::FileUnreadable, message).caused_by(cause)
}
