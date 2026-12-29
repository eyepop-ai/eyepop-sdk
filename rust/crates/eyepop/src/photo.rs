use std::path::PathBuf;

use bytes::Bytes;

/// A photo, in memory or in a file.
#[derive(Debug, Clone)]
pub struct Photo {
    pub(crate) image: Image,
}

#[derive(Debug, Clone)]
pub(crate) enum Image {
    Bytes(Bytes),
    File(PathBuf),
}

/// What a run was given.
#[derive(Debug, Clone)]
#[non_exhaustive]
pub enum Source {
    /// A photo, also one given as its bytes.
    Photo(Photo),
}

impl Photo {
    /// A photo by its bytes, such as those of a JPEG.
    pub fn bytes(bytes: impl Into<Bytes>) -> Self {
        let image = Image::Bytes(bytes.into());
        Self { image }
    }

    /// A photo in a file, which is read when the run starts.
    pub fn file(path: impl Into<PathBuf>) -> Self {
        let image = Image::File(path.into());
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
