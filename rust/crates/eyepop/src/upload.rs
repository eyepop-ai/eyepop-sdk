use crate::protocol::Message;

#[derive(Debug, Clone, Copy)]
pub(crate) struct Upload {
    credit: i64,
    is_over: bool,
}

#[derive(Debug, Clone, Copy)]
pub(crate) enum UploadEvent {
    Send { credit: i64 },
    Credit { bytes: i64 },
    ChunkSent { bytes: i64 },
    StreamEnded,
    End,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub(crate) enum UploadAction {
    Chunk { bytes_at_most: i64 },
    Uploaded,
}

#[derive(Debug, Clone, Copy)]
pub(crate) struct UploadStep {
    pub(crate) upload: Upload,
    pub(crate) action: Option<UploadAction>,
}

impl Upload {
    pub(crate) fn new() -> Self {
        Self {
            credit: 0,
            is_over: false,
        }
    }

    pub(crate) fn is_over(&self) -> bool {
        self.is_over
    }
}

impl UploadEvent {
    pub(crate) fn of(message: &Message) -> Option<Self> {
        match message {
            Message::Send { credit, .. } => Some(Self::Send {
                credit: credit.unwrap_or_default(),
            }),
            Message::Credit { bytes, .. } => Some(Self::Credit {
                bytes: bytes.unwrap_or_default(),
            }),
            Message::End { .. } => Some(Self::End),
            _ => None,
        }
    }
}

pub(crate) fn on_upload(upload: Upload, event: UploadEvent) -> UploadStep {
    if upload.is_over {
        return quiet(upload);
    }
    match event {
        UploadEvent::Send { credit } => next_step(Upload { credit, ..upload }),
        UploadEvent::Credit { bytes } => {
            let credit = upload.credit + bytes;
            next_step(Upload { credit, ..upload })
        }
        UploadEvent::ChunkSent { bytes } => {
            let credit = upload.credit - bytes;
            next_step(Upload { credit, ..upload })
        }
        UploadEvent::StreamEnded => UploadStep {
            upload: over(upload),
            action: Some(UploadAction::Uploaded),
        },
        UploadEvent::End => quiet(over(upload)),
    }
}

fn next_step(upload: Upload) -> UploadStep {
    let chunk = UploadAction::Chunk {
        bytes_at_most: upload.credit,
    };
    let action = (upload.credit > 0).then_some(chunk);
    UploadStep { upload, action }
}

fn quiet(upload: Upload) -> UploadStep {
    UploadStep {
        upload,
        action: None,
    }
}

fn over(upload: Upload) -> Upload {
    Upload {
        is_over: true,
        ..upload
    }
}

#[cfg(test)]
mod tests {
    use super::{Upload, UploadAction, UploadEvent, on_upload};

    fn actions_on(events: impl IntoIterator<Item = UploadEvent>) -> Vec<Option<UploadAction>> {
        let mut upload = Upload::new();
        let act = |event| {
            let step = on_upload(upload, event);
            upload = step.upload;
            step.action
        };
        events.into_iter().map(act).collect()
    }

    #[test]
    fn an_upload_asks_for_no_more_than_its_credit_and_says_uploaded_when_the_stream_ends() {
        let events = [
            UploadEvent::Send { credit: 10 },
            UploadEvent::ChunkSent { bytes: 6 },
            UploadEvent::ChunkSent { bytes: 4 },
            UploadEvent::Credit { bytes: 3 },
            UploadEvent::StreamEnded,
            UploadEvent::Credit { bytes: 5 },
        ];

        let actions = actions_on(events);

        let chunk = |bytes_at_most| Some(UploadAction::Chunk { bytes_at_most });
        let uploaded = Some(UploadAction::Uploaded);
        assert_eq!(
            actions,
            [chunk(10), chunk(4), None, chunk(3), uploaded, None]
        );
    }

    #[test]
    fn an_upload_is_over_once_its_source_ends() {
        let events = [UploadEvent::End, UploadEvent::Credit { bytes: 5 }];

        let actions = actions_on(events);

        assert_eq!(actions, [None, None]);
    }
}
