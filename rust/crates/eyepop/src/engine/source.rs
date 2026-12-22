use crate::protocol::{
    Camera, ComponentParams, GroupMember, GroupMemberUpload, GroupMemberUploadUpload,
    GroupMemberUrl, Roi, SetSource, SetSourceMode, SetSourceUpload,
};
use serde_json::Map;
use std::sync::Arc;

#[derive(Debug, Clone, PartialEq)]
pub(crate) struct Source {
    pub media: Media,
    pub options: SourceOptions,
}

#[derive(Debug, Clone, PartialEq, Eq)]
pub(crate) enum Media {
    Url(String),
    Asset(String),
    Upload(Upload),
    Group(Vec<Member>),
}

#[derive(Debug, Clone, PartialEq, Eq)]
pub(crate) enum Member {
    Url(String),
    Upload(Upload),
}

#[derive(Debug, Clone, PartialEq, Eq)]
pub(crate) struct Upload {
    pub content_type: String,
    pub content: UploadContent,
}

#[derive(Debug, Clone, PartialEq, Eq)]
pub(crate) enum UploadContent {
    Bytes(Arc<[u8]>),
    /// The shell keeps how to open the stream; the core asks it to read by Run id and member.
    Stream {
        length: Option<u64>,
    },
}

impl UploadContent {
    pub fn length(&self) -> Option<u64> {
        match self {
            UploadContent::Bytes(bytes) => u64::try_from(bytes.len()).ok(),
            UploadContent::Stream { length } => *length,
        }
    }
}

#[derive(Debug, Clone, Default, PartialEq)]
pub(crate) struct SourceOptions {
    pub params: Option<Vec<ComponentParams>>,
    pub roi: Option<Roi>,
    pub camera: Option<Camera>,
    pub fps: Option<String>,
    pub live: bool,
    pub preempt: bool,
}

const STREAM_SCHEMES: [&str; 4] = ["rtsp://", "rtsps://", "rtmp://", "rtmps://"];

impl Source {
    /// A stream url is live by itself, as on the server, and false is never sent. A group is never live.
    pub fn is_live(&self) -> bool {
        match &self.media {
            Media::Group(_) => false,
            Media::Url(url) => self.options.live || is_stream(url),
            Media::Asset(_) | Media::Upload(_) => self.options.live,
        }
    }

    pub fn command(&self, id: &str) -> SetSource {
        let options = &self.options;
        let mut command = SetSource {
            id: id.to_string(),
            url: None,
            asset_uuid: None,
            upload: None,
            group: None,
            params: options.params.clone(),
            fps: options.fps.clone(),
            roi: options.roi.clone(),
            camera: options.camera.clone(),
            live: options.live.then_some(true),
            mode: options.preempt.then_some(SetSourceMode::Preempt),
            raw: Map::new(),
        };
        match &self.media {
            Media::Url(url) => command.url = Some(url.clone()),
            Media::Asset(uuid) => command.asset_uuid = Some(uuid.clone()),
            Media::Upload(upload) => {
                command.upload = Some(SetSourceUpload {
                    content_type: upload.content_type.clone(),
                    raw: Map::new(),
                });
            }
            Media::Group(members) => command.group = Some(members.iter().map(member).collect()),
        }
        command
    }
}

fn is_stream(url: &str) -> bool {
    let url = url.to_ascii_lowercase();
    STREAM_SCHEMES.iter().any(|scheme| url.starts_with(scheme))
}

fn member(member: &Member) -> GroupMember {
    match member {
        Member::Url(url) => GroupMember::GroupMemberUrl(GroupMemberUrl {
            url: url.clone(),
            raw: Map::new(),
        }),
        Member::Upload(upload) => GroupMember::GroupMemberUpload(GroupMemberUpload {
            upload: GroupMemberUploadUpload {
                content_type: upload.content_type.clone(),
                // Only a combined group states the length of a member, and a group goes in chunks.
                bytes: None,
                raw: Map::new(),
            },
            raw: Map::new(),
        }),
    }
}
