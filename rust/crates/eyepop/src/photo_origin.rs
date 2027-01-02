use bytes::Bytes;

use crate::local_file::{OpenFile, bytes_of, content_type_of, path_of};
use crate::photo::{Image, LocalImage};
use crate::protocol::{GroupMember, GroupMemberUploadUpload, SetSourceUpload};
use crate::source_options::SetSourceOrigin;
use crate::{Error, ErrorCode, Photo};

const UNTYPED_IMAGE: &str = "image/*";

/// Where EyePop gets a photo from: what its `setSource` says, and the bytes that go with it.
#[derive(Default)]
pub(crate) struct PhotoOrigin {
    pub(crate) set_source: SetSourceOrigin,
    pub(crate) media: Option<Bytes>,
}

pub(crate) async fn origin_of(image: &Image, open_file: &OpenFile) -> Result<PhotoOrigin, Error> {
    let mut origin = PhotoOrigin::default();
    match image {
        Image::Local(local_image) => {
            let image_bytes = bytes_of(local_image, open_file).await?;
            let content_type = image_type_of(local_image).to_owned();
            origin.set_source.upload = Some(SetSourceUpload { content_type });
            origin.media = Some(image_bytes);
        }
        Image::Address(address) => origin.set_source.url = Some(address.clone()),
        Image::Asset(asset_uuid) => origin.set_source.asset_uuid = Some(asset_uuid.clone()),
        Image::Group(members) => return group_origin_of(members, open_file).await,
    }
    Ok(origin)
}

/// The uploaded members follow the command back to back, in member order.
async fn group_origin_of(members: &[Photo], open_file: &OpenFile) -> Result<PhotoOrigin, Error> {
    let mut group = Vec::new();
    let mut uploaded_bytes = Vec::new();
    for member in members {
        let group_member = match &member.image {
            Image::Address(address) => GroupMember {
                url: Some(address.clone()),
                upload: None,
            },
            Image::Local(local_image) => {
                let image_bytes = bytes_of(local_image, open_file).await?;
                let upload = GroupMemberUploadUpload {
                    content_type: image_type_of(local_image).to_owned(),
                    bytes: Some(image_bytes.len() as i64),
                };
                uploaded_bytes.extend_from_slice(&image_bytes);
                GroupMember {
                    url: None,
                    upload: Some(upload),
                }
            }
            Image::Asset(_) | Image::Group(_) => {
                let message = "A group takes photos from bytes, files and addresses.".to_owned();
                return Err(Error::new(ErrorCode::InvalidRequest, message));
            }
        };
        group.push(group_member);
    }
    let set_source = SetSourceOrigin {
        group: Some(group),
        ..SetSourceOrigin::default()
    };
    let media = (!uploaded_bytes.is_empty()).then(|| Bytes::from(uploaded_bytes));
    Ok(PhotoOrigin { set_source, media })
}

fn image_type_of(local_image: &LocalImage) -> &'static str {
    let LocalImage::File(written_path) = local_image else {
        return UNTYPED_IMAGE;
    };
    let path = path_of(written_path);
    let file_type = content_type_of(&path);
    if file_type.starts_with("image/") {
        file_type
    } else {
        UNTYPED_IMAGE
    }
}
