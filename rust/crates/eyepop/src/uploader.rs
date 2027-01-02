use std::path::PathBuf;
use std::sync::Arc;

use tokio::io::AsyncReadExt;
use tokio::sync::Mutex;

use crate::local_file::{ByteStream, OpenFile, path_of, unreadable};
use crate::media::Origin;
use crate::protocol::Command;
use crate::socket::{Socket, UploadEvents};
use crate::upload::{Upload, UploadAction, UploadEvent, on_upload};
use crate::{Error, ErrorCode};

const FILE_SLICE_BYTES: usize = 64 * 1024;

pub(crate) type MediaBytes = Arc<Mutex<ReadSoFar>>;

pub(crate) struct ReadSoFar {
    stream: ByteStream,
    was_read: bool,
}

/// What a run uploads: a file, which every try opens again, or the app's reader, which only reads
/// on.
pub(crate) enum UploadedMedia {
    File(PathBuf),
    Reader(MediaBytes),
}

impl UploadedMedia {
    /// `None` is an address, which EyePop reads itself.
    pub(crate) fn of(origin: &Origin) -> Result<Option<Self>, Error> {
        match origin {
            Origin::Address(_) => Ok(None),
            Origin::File(written_path) => {
                let path = path_of(written_path);
                Ok(Some(Self::File(path)))
            }
            Origin::Reader(app_reader) => {
                let already_run = || {
                    let message = "The reader of this media was already run.".to_owned();
                    Error::new(ErrorCode::FileUnreadable, message)
                };
                let stream = app_reader.take().ok_or_else(already_run)?;
                let media_bytes = unread(stream);
                Ok(Some(Self::Reader(media_bytes)))
            }
        }
    }

    pub(crate) async fn open(&self, open_file: &OpenFile) -> Result<MediaBytes, Error> {
        match self {
            Self::File(path) => {
                let opening = open_file(path.clone());
                let stream = opening.await.map_err(unreadable)?;
                Ok(unread(stream))
            }
            Self::Reader(media_bytes) => Ok(media_bytes.clone()),
        }
    }

    pub(crate) async fn can_be_sent_again(&self) -> bool {
        match self {
            Self::File(_) => true,
            Self::Reader(media_bytes) => !media_bytes.lock().await.was_read,
        }
    }
}

fn unread(stream: ByteStream) -> MediaBytes {
    let read_so_far = ReadSoFar {
        stream,
        was_read: false,
    };
    Arc::new(Mutex::new(read_so_far))
}

/// Sends the bytes as the server gives credit for them. A socket that fails ends the upload
/// quietly, because the source's answers say why it failed.
pub(crate) async fn send_upload(
    socket: Socket,
    source_id: &'static str,
    media_bytes: MediaBytes,
    mut events: UploadEvents,
) -> Result<(), Error> {
    let mut upload = Upload::new();
    let mut slice_room = vec![0; FILE_SLICE_BYTES];
    while let Some(event) = events.recv().await {
        let mut step = on_upload(upload, event);
        upload = step.upload;
        while let Some(UploadAction::Chunk { bytes_at_most }) = step.action {
            let credit = usize::try_from(bytes_at_most).unwrap_or(usize::MAX);
            let room_length = credit.min(slice_room.len());
            let room = &mut slice_room[..room_length];
            let mut media = media_bytes.lock().await;
            let byte_count = media.stream.read(room).await.map_err(unreadable)?;
            // A read that is dropped while it waits has taken nothing, so the next try loses nothing.
            media.was_read |= byte_count > 0;
            drop(media);
            let chunk_event = if byte_count == 0 {
                UploadEvent::StreamEnded
            } else {
                let file_slice = &slice_room[..byte_count];
                if socket.send_chunk(file_slice).await.is_err() {
                    return Ok(());
                }
                UploadEvent::ChunkSent {
                    bytes: byte_count as i64,
                }
            };
            step = on_upload(upload, chunk_event);
            upload = step.upload;
        }
        if step.action == Some(UploadAction::Uploaded) {
            let uploaded = Command::Uploaded {
                id: source_id.to_owned(),
                member: None,
            };
            // The source's answers say why a socket failed.
            let _ = socket.send(&uploaded).await;
        }
        if upload.is_over() {
            break;
        }
    }
    Ok(())
}
