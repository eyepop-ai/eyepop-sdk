use std::fmt;
use std::path::PathBuf;

use bytes::Bytes;

use crate::media::{is_path, without_user_info_and_query};
use crate::{Media, SourceOptions};

/// One photo, or several images run as one.
#[derive(Clone)]
pub struct Photo {
    pub(crate) image: Image,
    pub options: SourceOptions,
}

#[derive(Clone)]
pub(crate) enum Image {
    Local(LocalImage),
    Address(String),
    Asset(String),
    Group(Vec<Photo>),
}

/// An image whose bytes the SDK has, or can read.
#[derive(Clone)]
pub(crate) enum LocalImage {
    Bytes(Bytes),
    File(PathBuf),
}

#[derive(Debug, Clone)]
#[non_exhaustive]
pub enum Source {
    Photo(Box<Photo>),
    Media(Box<Media>),
}

impl Photo {
    pub fn bytes(bytes: impl Into<Bytes>) -> Self {
        let shared_bytes = bytes.into();
        let local_image = LocalImage::Bytes(shared_bytes);
        Self::of(Image::Local(local_image))
    }

    pub fn file(path: impl Into<PathBuf>) -> Self {
        let owned_path = path.into();
        let local_image = LocalImage::File(owned_path);
        Self::of(Image::Local(local_image))
    }

    /// A string without a scheme is the path of a file.
    pub fn url(address: impl Into<String>) -> Self {
        let written = address.into();
        if is_path(&written) {
            return Self::file(written);
        }
        Self::of(Image::Address(written))
    }

    /// An image asset of a dataset.
    pub fn asset(asset_uuid: impl Into<String>) -> Self {
        let owned_asset_uuid = asset_uuid.into();
        Self::of(Image::Asset(owned_asset_uuid))
    }

    /// Several images run as one inference, with one result, in the order the ability sees them.
    /// A member is bytes, a file or an address, and only the group's options count.
    pub fn group<Member: Into<Photo>>(members: impl IntoIterator<Item = Member>) -> Self {
        let photos = members.into_iter().map(Into::into).collect();
        Self::of(Image::Group(photos))
    }

    /// The address or path this photo was made from.
    pub fn address(&self) -> Option<&str> {
        match &self.image {
            Image::Address(address) => Some(address),
            Image::Local(LocalImage::File(path)) => path.to_str(),
            _ => None,
        }
    }

    pub fn asset_uuid(&self) -> Option<&str> {
        match &self.image {
            Image::Asset(asset_uuid) => Some(asset_uuid),
            _ => None,
        }
    }

    fn of(image: Image) -> Self {
        Self {
            image,
            options: SourceOptions::default(),
        }
    }
}

impl fmt::Debug for Photo {
    fn fmt(&self, formatter: &mut fmt::Formatter) -> fmt::Result {
        let mut shown = formatter.debug_struct("Photo");
        match &self.image {
            Image::Local(LocalImage::Bytes(bytes)) => shown.field("bytes", &bytes.len()),
            Image::Local(LocalImage::File(path)) => {
                let written = path.to_string_lossy();
                shown.field("path", &without_user_info_and_query(&written))
            }
            Image::Address(address) => {
                shown.field("address", &without_user_info_and_query(address))
            }
            Image::Asset(asset_uuid) => shown.field("asset_uuid", asset_uuid),
            Image::Group(members) => shown.field("group", members),
        };
        shown.field("options", &self.options).finish()
    }
}

impl From<Photo> for Source {
    fn from(photo: Photo) -> Self {
        Self::Photo(Box::new(photo))
    }
}

impl From<Media> for Source {
    fn from(media: Media) -> Self {
        Self::Media(Box::new(media))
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
