use std::path::PathBuf;

use bytes::Bytes;

use crate::Media;

#[derive(Debug, Clone)]
pub struct Photo {
    pub(crate) image: Image,
}

#[derive(Debug, Clone)]
pub(crate) enum Image {
    Bytes(Bytes),
    File(PathBuf),
}

#[derive(Debug, Clone)]
#[non_exhaustive]
pub enum Source {
    Photo(Photo),
    Media(Box<Media>),
}

impl Photo {
    pub fn bytes(bytes: impl Into<Bytes>) -> Self {
        let shared_bytes = bytes.into();
        let image = Image::Bytes(shared_bytes);
        Self { image }
    }

    pub fn file(path: impl Into<PathBuf>) -> Self {
        let owned_path = path.into();
        let image = Image::File(owned_path);
        Self { image }
    }
}

impl From<Vec<u8>> for Photo {
    fn from(bytes: Vec<u8>) -> Self {
        Self::bytes(bytes)
    }
}

impl From<Bytes> for Photo {
    fn from(bytes: Bytes) -> Self {
        Self::bytes(bytes)
    }
}
