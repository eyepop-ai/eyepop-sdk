use super::error::{Error, StreamError};
use super::frame_codec::{Frame, Malformed};
use super::source::Source;
use super::supervision::Failure;
use super::timers::TimerId;
use super::uploads::UploadToken;
use crate::protocol::{GetGraphFormat, Message, Pop, RunMessage};
use serde_json::Value;
use std::time::{Duration, SystemTime};

/// When a step happens, and its random value in [0, 1].
#[derive(Debug, Clone, Copy, PartialEq)]
pub(crate) struct Moment {
    /// The wall clock, for the expiry of a token only.
    pub now: SystemTime,
    /// A monotonic reading, for every measured duration, so a jump of the wall clock cannot end a window early.
    pub elapsed: Duration,
    pub random: f64,
}

#[derive(Debug, Clone, PartialEq)]
pub(crate) enum Input {
    SetPop(Pop),
    SetSource(Source),
    StopSource(String),
    GetGraph {
        format: GetGraphFormat,
        verbose: Option<bool>,
    },
    Ping,
    Quit,
    Elapsed(TimerId),
    /// What one socket or connect attempt reports, with the epoch of the connect that made it. The step drops a stale one.
    Reported {
        epoch: u64,
        report: Report,
    },
}

#[derive(Debug, Clone, PartialEq)]
pub(crate) enum Report {
    Exchanged {
        expires_at: SystemTime,
    },
    Opened,
    /// The shell is about to wait for a frame.
    Reading,
    Received(Box<Message>),
    Malformed(Malformed),
    Failed(Failure),
    UploadRead {
        token: UploadToken,
        data: Vec<u8>,
        stream: StreamPosition,
    },
    UploadFailed {
        token: UploadToken,
        cause: StreamError,
    },
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub(crate) enum StreamPosition {
    MoreToRead,
    AtEnd,
}

#[derive(Debug, Clone, PartialEq)]
pub(crate) enum Output {
    /// The id the state gave the command or Run the input made.
    Issued(String),
    Send(Frame),
    ReadUpload(ReadUpload),
    Deliver {
        run_id: String,
        message: Box<RunMessage>,
    },
    CloseRun {
        run_id: String,
        outcome: Outcome,
    },
    Completed {
        command_id: String,
        answer: Value,
    },
    CommandFailed {
        command_id: String,
        error: Error,
    },
    Connect {
        epoch: u64,
        token: TokenUse,
    },
    /// Keep the socket that opened. Without it the shell closes that socket.
    Accept {
        epoch: u64,
    },
    /// Close the socket or abandon the connect in flight, and stay without one until the next command. A `quit` is flushed first.
    GoIdle {
        reason: IdleReason,
        socket: SocketFate,
    },
    CloseSocket,
    StartTimer {
        id: TimerId,
        delay: Duration,
    },
    CancelTimer(TimerId),
}

/// Answered with `UploadRead` or `UploadFailed`, which echo the epoch and the token. A source sent again gets a new token.
#[derive(Debug, Clone, PartialEq, Eq)]
pub(crate) struct ReadUpload {
    pub epoch: u64,
    pub token: UploadToken,
    pub run_id: String,
    pub member: Option<i64>,
    pub extent: ReadExtent,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub(crate) enum ReadExtent {
    /// All of the content, which has this many bytes.
    Whole(u64),
    /// The next bytes, at most this many.
    UpTo(u64),
}

#[derive(Debug, Clone, PartialEq)]
pub(crate) enum Outcome {
    /// The source ended, or the caller cancelled it.
    Ended,
    Failed(Error),
    /// The caller's own stream failed, which is not a failure of the SDK.
    StreamFailed(StreamError),
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub(crate) enum TokenUse {
    Held,
    Exchange,
}

/// Why the Pipeline goes idle.
#[derive(Debug, Clone, PartialEq, Eq)]
pub(crate) enum IdleReason {
    /// The caller closed the Pipeline.
    ClosedByCaller,
    /// The server closed a socket that had no work.
    IdleSocketClosed,
    GaveUp(Error),
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub(crate) enum SocketFate {
    /// It still works, so the shell flushes what is queued before it closes it.
    ToBeClosed,
    /// It failed or the server closed it, so there is nothing to flush.
    AlreadyFailed,
}
