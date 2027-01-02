use std::time::Duration;

use serde_json::{Map, Value};
use tokio::sync::mpsc;

use crate::{Error, StatusState};

/// Where a playing run puts its events. Sending fails only once nobody listens, which is a run
/// that is being dropped.
pub(crate) type Report = mpsc::Sender<RunEvent>;

#[derive(Debug, Clone)]
pub enum RunEvent {
    Result(crate::Result),
    Status(Status),
    End(RunEnd),
}

/// What a run waits for, or a warning about it. It never ends the run.
#[derive(Debug, Clone)]
#[non_exhaustive]
pub struct Status {
    pub state: StatusState,
    /// EyePop's words for the state, when it sent some.
    pub message: Option<String>,
    /// The ability that waits, when one does.
    pub ability: Option<String>,
    /// Retrying: why the last try failed.
    pub error: Option<Error>,
    /// Retrying: the wait before the next try.
    pub retry_in: Option<Duration>,
    /// Dropped: how many predictions EyePop left out because the app read too slowly.
    pub count: Option<i64>,
    /// Recording: the id that reads the recording back.
    pub media_id: Option<String>,
    /// Warning: EyePop's details, such as the output that drops events.
    pub info: Option<Map<String, Value>>,
}

impl Status {
    pub(crate) fn of(state: StatusState) -> Self {
        Self {
            state,
            message: None,
            ability: None,
            error: None,
            retry_in: None,
            count: None,
            media_id: None,
            info: None,
        }
    }
}

#[derive(Debug, Clone)]
#[non_exhaustive]
pub struct RunEnd {
    /// What EyePop reported for the run. A dropped connection can leave out its last seconds.
    pub compute_units: f64,
    pub reason: RunEndReason,
    /// For a livestream: the frames EyePop skipped to keep up, over every reconnect.
    pub dropped_frames: Option<i64>,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
#[non_exhaustive]
pub enum RunEndReason {
    Eos,
    Stopped,
    Preempted,
}
