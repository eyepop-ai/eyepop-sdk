use crate::engine::error::{Error, StreamError};
use crate::engine::frame_codec::{Frame, Malformed};
use crate::engine::io::{
    Input, Moment, Outcome, Output, ReadUpload, Report, StreamPosition, TokenUse,
};
use crate::engine::machine::step;
use crate::engine::settings::Settings;
use crate::engine::source::{Media, Source, SourceOptions, Upload, UploadContent};
use crate::engine::state::{Phase, State};
use crate::engine::supervision::Failure;
use crate::engine::timers::{TimerId, TimerKind};
use crate::protocol::{EndMessageReason, Message, Pop, RunMessage};
use serde_json::{Value, json};
use std::sync::Arc;
use std::time::{Duration, SystemTime, UNIX_EPOCH};

pub const HOUR: Duration = Duration::from_hours(1);

/// Drives the core as a shell would: it stamps what the latest socket reports with the epoch of the state.
#[derive(Clone)]
pub struct Session {
    pub state: State,
    pub out: Vec<Output>,
    pub random: f64,
    elapsed: Duration,
}

impl Session {
    pub fn with(settings: Settings) -> Session {
        Session {
            state: State::new(settings),
            out: Vec::new(),
            random: 0.5,
            elapsed: Duration::ZERO,
        }
    }

    pub fn new() -> Session {
        Session::with(Settings::default())
    }

    /// The socket is open, the token lasts an hour and an empty pop has applied. Ids continue from "2".
    pub fn opened() -> Session {
        let mut session = Session::new();
        session.feed(Input::SetPop(empty_pop()));
        session.exchanged(HOUR);
        session.open();
        session.hear(json!({"type": "result", "id": "1"}));
        session.out.clear();
        session
    }

    pub fn advance(&mut self, seconds: u64) -> &mut Session {
        self.elapsed += Duration::from_secs(seconds);
        self
    }

    pub fn now(&self) -> SystemTime {
        UNIX_EPOCH + Duration::from_secs(1_800_000_000) + self.elapsed
    }

    pub fn feed(&mut self, input: Input) {
        let moment = Moment {
            now: self.now(),
            elapsed: self.elapsed,
            random: self.random,
        };
        (self.state, self.out) = step(self.state.clone(), input, moment);
    }

    pub fn report(&mut self, report: Report) {
        let epoch = self.state.epoch;
        self.feed(Input::Reported { epoch, report });
    }

    pub fn hear(&mut self, message: Value) {
        self.report(received(message));
    }

    pub fn refuse(&mut self, id: &str, code: &str) {
        self.hear(json!({"type": "error", "id": id, "error": code, "message": "no"}));
    }

    pub fn malformed(&mut self, reason: &str) {
        self.report(Report::Malformed(Malformed(reason.to_string())));
    }

    pub fn exchanged(&mut self, lifetime: Duration) {
        let expires_at = self.now() + lifetime;
        self.report(Report::Exchanged { expires_at });
    }

    /// The socket of the latest connect opens, once any backoff is over.
    pub fn open(&mut self) {
        self.end_backoff();
        self.report(Report::Opened);
    }

    /// The current socket or connect attempt fails, once any backoff is over.
    pub fn fail(&mut self, failure: Failure) {
        self.end_backoff();
        self.report(Report::Failed(failure));
    }

    fn end_backoff(&mut self) {
        if self.state.phase == Phase::BackingOff {
            self.elapse(&TimerKind::Backoff);
        }
    }

    pub fn elapse(&mut self, kind: &TimerKind) {
        self.feed(Input::Elapsed(self.timer(kind).unwrap()));
    }

    pub fn timer(&self, kind: &TimerKind) -> Option<TimerId> {
        self.state
            .timers
            .armed()
            .iter()
            .find(|timer| timer.kind == *kind)
            .map(|timer| timer.id)
    }

    /// The delay the last step gave the timer.
    pub fn delay(&self, kind: &TimerKind) -> Option<Duration> {
        let armed = self.timer(kind)?;
        self.out.iter().find_map(|output| match output {
            Output::StartTimer { id, delay } if *id == armed => Some(*delay),
            _ => None,
        })
    }

    pub fn set_source(&mut self, source: Source) -> String {
        self.feed(Input::SetSource(source));
        self.issued()
    }

    pub fn set_pop(&mut self) -> String {
        self.feed(Input::SetPop(another_pop()));
        self.issued()
    }

    pub fn ping(&mut self) -> String {
        self.feed(Input::Ping);
        self.issued()
    }

    pub fn cancel(&mut self, id: &str) {
        self.feed(Input::StopSource(id.to_string()));
    }

    pub fn issued(&self) -> String {
        let ids = self.out.iter().filter_map(|output| match output {
            Output::Issued(id) => Some(id.clone()),
            _ => None,
        });
        only(ids)
    }

    /// The text frames of the last step, as JSON.
    pub fn sent(&self) -> Vec<Value> {
        let texts = self.out.iter().filter_map(|output| match output {
            Output::Send(Frame::Text(text)) => Some(serde_json::from_str(text).unwrap()),
            _ => None,
        });
        texts.collect()
    }

    pub fn sent_binary(&self) -> Vec<Vec<u8>> {
        let frames = self.out.iter().filter_map(|output| match output {
            Output::Send(Frame::Binary(bytes)) => Some(bytes.clone()),
            _ => None,
        });
        frames.collect()
    }

    pub fn reads(&self) -> Vec<ReadUpload> {
        let reads = self.out.iter().filter_map(|output| match output {
            Output::ReadUpload(read) => Some(read.clone()),
            _ => None,
        });
        reads.collect()
    }

    pub fn closed_runs(&self) -> Vec<(String, Outcome)> {
        let closed = self.out.iter().filter_map(|output| match output {
            Output::CloseRun { run_id, outcome } => Some((run_id.clone(), outcome.clone())),
            _ => None,
        });
        closed.collect()
    }

    pub fn failed_commands(&self) -> Vec<(String, Error)> {
        let failed = self.out.iter().filter_map(|output| match output {
            Output::CommandFailed { command_id, error } => {
                Some((command_id.clone(), error.clone()))
            }
            _ => None,
        });
        failed.collect()
    }

    pub fn connects(&self) -> Vec<TokenUse> {
        let connects = self.out.iter().filter_map(|output| match output {
            Output::Connect { token, .. } => Some(*token),
            _ => None,
        });
        connects.collect()
    }

    pub fn ends(&self, id: &str) -> Vec<EndMessageReason> {
        let ends = self.out.iter().filter_map(|output| match output {
            Output::Deliver { run_id, message } if run_id == id => match &**message {
                RunMessage::EndMessage(end) => Some(end.reason),
                _ => None,
            },
            _ => None,
        });
        ends.collect()
    }

    pub fn last_error(&self) -> &Error {
        self.state.diagnostics.last_error.as_ref().unwrap()
    }
}

pub fn only<T: std::fmt::Debug>(items: impl IntoIterator<Item = T>) -> T {
    let mut items: Vec<T> = items.into_iter().collect();
    assert_eq!(items.len(), 1, "want one item, got {items:?}");
    items.remove(0)
}

pub fn received(message: Value) -> Report {
    Report::Received(Box::new(Message::decode(&message)))
}

pub fn read_answer(read: &ReadUpload, data: Vec<u8>, stream: StreamPosition) -> Input {
    Input::Reported {
        epoch: read.epoch,
        report: Report::UploadRead {
            token: read.token,
            data,
            stream,
        },
    }
}

pub fn read_failure(read: &ReadUpload, cause: &StreamError) -> Input {
    Input::Reported {
        epoch: read.epoch,
        report: Report::UploadFailed {
            token: read.token,
            cause: cause.clone(),
        },
    }
}

pub fn stream_error() -> StreamError {
    StreamError(Arc::new(std::io::Error::other(
        "the caller's stream failed",
    )))
}

pub fn empty_pop() -> Pop {
    Pop::from_json(&json!({"components": []})).unwrap()
}

pub fn another_pop() -> Pop {
    Pop::from_json(&json!({"components": [{"type": "tracing"}]})).unwrap()
}

pub fn of(media: Media) -> Source {
    Source {
        media,
        options: SourceOptions::default(),
    }
}

pub fn url() -> Source {
    of(Media::Url("https://example.com/a.jpg".to_string()))
}

pub fn live(source: Source) -> Source {
    let options = SourceOptions {
        live: true,
        ..source.options
    };
    Source { options, ..source }
}

pub fn preempting(source: Source) -> Source {
    let options = SourceOptions {
        preempt: true,
        ..source.options
    };
    Source { options, ..source }
}

pub fn upload(content: UploadContent) -> Upload {
    Upload {
        content_type: "image/jpeg".to_string(),
        content,
    }
}

pub fn bytes(length: usize) -> UploadContent {
    UploadContent::Bytes(vec![0; length].into())
}

pub fn stream(length: Option<u64>) -> UploadContent {
    UploadContent::Stream { length }
}

pub fn upload_source(content: UploadContent) -> Source {
    of(Media::Upload(upload(content)))
}

pub fn dropped() -> Failure {
    closed(1001, None)
}

pub fn closed(code: u16, reason: Option<&str>) -> Failure {
    Failure::SocketClosed {
        code: Some(code),
        reason: reason.map(str::to_string),
    }
}

pub fn upgrade(status: impl Into<Option<u16>>) -> Failure {
    Failure::Upgrade {
        status: status.into(),
        retry_after: None,
    }
}

pub fn exchange(status: u16) -> Failure {
    Failure::Exchange {
        status: Some(status),
        retry_after: None,
    }
}
