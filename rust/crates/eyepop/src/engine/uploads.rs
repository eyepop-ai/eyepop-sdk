use super::frame_codec;
use super::io::{Output, ReadExtent, ReadUpload, StreamPosition};
use crate::protocol::{Command, SetSource, Uploaded};
use serde_json::Map;

const CHUNK_SIZE: u64 = 64 * 1024;

/// Names one send of one upload, so an answer to a read of an earlier send finds nothing.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub(crate) struct UploadToken(u64);

#[derive(Debug, Clone, PartialEq)]
struct UploadTask {
    run_id: String,
    token: UploadToken,
    transfer: Transfer,
}

#[derive(Debug, Clone, PartialEq)]
enum Transfer {
    /// Waits for all its bytes, to go with its header in one frame.
    Whole {
        header: Box<SetSource>,
    },
    Chunked(Chunked),
}

#[derive(Debug, Clone, PartialEq)]
struct Chunked {
    member: Option<i64>,
    length: Option<u64>,
    sent: u64,
    credit: u64,
    reading: bool,
}

/// The uploads on the current socket, in the order they are sent.
#[derive(Debug, Clone, Default, PartialEq)]
pub(crate) struct Uploads {
    tasks: Vec<UploadTask>,
    last_token: u64,
}

impl Uploads {
    pub fn read_whole(&mut self, epoch: u64, header: SetSource, length: u64) -> Output {
        let run_id = header.id.clone();
        let token = self.add(
            &run_id,
            Transfer::Whole {
                header: Box::new(header),
            },
        );
        Output::ReadUpload(ReadUpload {
            epoch,
            token,
            run_id,
            member: None,
            extent: ReadExtent::Whole(length),
        })
    }

    /// Reads nothing until the server grants credit.
    pub fn add_chunked(&mut self, run_id: &str, member: Option<i64>, length: Option<u64>) {
        self.add(
            run_id,
            Transfer::Chunked(Chunked {
                member,
                length,
                sent: 0,
                credit: 0,
                reading: false,
            }),
        );
    }

    fn add(&mut self, run_id: &str, transfer: Transfer) -> UploadToken {
        self.last_token = self.last_token.saturating_add(1);
        let token = UploadToken(self.last_token);
        self.tasks.push(UploadTask {
            run_id: run_id.to_string(),
            token,
            transfer,
        });
        token
    }

    pub fn grant(
        &mut self,
        epoch: u64,
        run_id: &str,
        member: Option<i64>,
        bytes: i64,
    ) -> Option<Output> {
        let upload = self
            .tasks
            .iter_mut()
            .filter(|task| task.run_id == run_id)
            .find_map(|task| match &mut task.transfer {
                Transfer::Chunked(chunked) if chunked.member == member => Some(chunked),
                _ => None,
            })?;
        upload.credit = upload
            .credit
            .saturating_add(u64::try_from(bytes).unwrap_or(0));
        self.read_next(epoch)
    }

    // Only the first chunked upload may send, because a chunk frame names no upload.
    fn read_next(&mut self, epoch: u64) -> Option<Output> {
        let (run_id, token, current) =
            self.tasks
                .iter_mut()
                .find_map(|task| match &mut task.transfer {
                    Transfer::Chunked(chunked) => Some((&task.run_id, task.token, chunked)),
                    Transfer::Whole { .. } => None,
                })?;
        if current.reading || current.credit == 0 {
            return None;
        }
        current.reading = true;
        let left = current
            .length
            .map_or(u64::MAX, |length| length.saturating_sub(current.sent));
        Some(Output::ReadUpload(ReadUpload {
            epoch,
            token,
            run_id: run_id.clone(),
            member: current.member,
            extent: ReadExtent::UpTo(current.credit.min(CHUNK_SIZE).min(left)),
        }))
    }

    pub fn bytes_read(
        &mut self,
        epoch: u64,
        token: UploadToken,
        data: &[u8],
        stream: StreamPosition,
    ) -> Vec<Output> {
        let Some(position) = self.tasks.iter().position(|task| task.token == token) else {
            return Vec::new();
        };
        let mut task = self.tasks.remove(position);
        let upload = match &mut task.transfer {
            Transfer::Whole { header } => {
                return vec![Output::Send(frame_codec::combined(header, data))];
            }
            Transfer::Chunked(chunked) => chunked,
        };
        let mut outputs = Vec::new();
        if !data.is_empty() {
            outputs.push(Output::Send(frame_codec::chunk(data)));
        }
        let count = u64::try_from(data.len()).unwrap_or(u64::MAX);
        upload.credit = upload.credit.saturating_sub(count);
        upload.sent = upload.sent.saturating_add(count);
        upload.reading = false;
        // With a known length the upload is over when its bytes are sent: waiting for an empty read would stall on spent credit.
        if stream == StreamPosition::AtEnd
            || upload.length.is_some_and(|length| length <= upload.sent)
        {
            let uploaded = Command::Uploaded(Uploaded {
                id: task.run_id,
                member: upload.member,
                raw: Map::new(),
            });
            outputs.push(Output::Send(frame_codec::encode(&uploaded)));
        } else {
            self.tasks.insert(position, task);
        }
        outputs.extend(self.read_next(epoch));
        outputs
    }

    /// The next upload may be waiting on this one, so a removal looks for the next read.
    pub fn remove(&mut self, epoch: u64, run_id: &str) -> Option<Output> {
        self.tasks.retain(|task| task.run_id != run_id);
        self.read_next(epoch)
    }

    pub fn clear(&mut self) {
        self.tasks.clear();
    }

    pub fn run_of(&self, token: UploadToken) -> Option<&str> {
        self.tasks
            .iter()
            .find(|task| task.token == token)
            .map(|task| task.run_id.as_str())
    }

    /// Whether the source waits for its bytes, so its `setSource` was never sent.
    pub fn is_unsent(&self, run_id: &str) -> bool {
        self.tasks
            .iter()
            .any(|task| task.run_id == run_id && matches!(task.transfer, Transfer::Whole { .. }))
    }
}
