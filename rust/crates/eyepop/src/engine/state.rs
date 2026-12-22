use super::credential::Credential;
use super::diagnostics::Diagnostics;
use super::error::{Error, StreamError};
use super::liveness::Liveness;
use super::reconnect_series::ReconnectSeries;
use super::settings::Settings;
use super::source::Source;
use super::timers::Timers;
use super::uploads::Uploads;
use super::waiting_list::WaitingList;
use crate::protocol::{Command, Pop};

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub(crate) enum Phase {
    Idle,
    Connecting,
    BackingOff,
    Open,
    Closed,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub(crate) enum SendState {
    Sent,
    /// Sent again and unanswered. The head of the waiting list waits for that answer.
    SentAgain,
    AwaitingResend,
}

/// Why a source is stopping. A cancel wins over a failed stream.
#[derive(Debug, Clone, PartialEq)]
pub(crate) enum StopCause {
    Cancelled,
    StreamFailed(StreamError),
}

#[derive(Debug, Clone, PartialEq)]
pub(crate) struct OpenSource {
    pub id: String,
    pub source: Source,
    pub send: SendState,
    /// The server answered or sent a message for it, so it has held a slot.
    pub accepted: bool,
    pub stop: Option<StopCause>,
}

impl OpenSource {
    pub fn new(id: String, source: Source) -> OpenSource {
        OpenSource {
            id,
            source,
            send: SendState::Sent,
            accepted: false,
            stop: None,
        }
    }

    pub fn is_stopping(&self) -> bool {
        self.stop.is_some()
    }

    pub fn is_live(&self) -> bool {
        self.source.options.live
    }
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub(crate) enum Origin {
    Caller,
    /// The `setPop` a reconnect sent: no caller waits for its answer.
    Reconnect,
}

#[derive(Debug, Clone, PartialEq)]
pub(crate) struct PendingCommand {
    pub id: String,
    pub command: Command,
    pub origin: Origin,
}

impl PendingCommand {
    pub fn sets_pop(&self) -> bool {
        matches!(self.command, Command::SetPop(_))
    }
}

#[derive(Debug, Clone, PartialEq)]
pub(crate) struct State {
    pub settings: Settings,
    pub phase: Phase,
    /// The pop that last applied.
    pub pop: Option<Pop>,
    /// Fails every command but a `setPop` while no pop works.
    pub pop_error: Option<Error>,
    pub sources: Vec<OpenSource>,
    pub pending: Vec<PendingCommand>,
    pub waiting: WaitingList,
    pub uploads: Uploads,
    pub timers: Timers,
    /// Counts connects.
    pub epoch: u64,
    pub credential: Credential,
    pub liveness: Liveness,
    pub series: ReconnectSeries,
    pub diagnostics: Diagnostics,
    last_id: u64,
}

impl State {
    pub fn new(settings: Settings) -> State {
        State {
            settings,
            phase: Phase::Idle,
            pop: None,
            pop_error: None,
            sources: Vec::new(),
            pending: Vec::new(),
            waiting: WaitingList::default(),
            uploads: Uploads::default(),
            timers: Timers::default(),
            epoch: 0,
            credential: Credential::default(),
            liveness: Liveness::default(),
            series: ReconnectSeries::default(),
            diagnostics: Diagnostics::default(),
            last_id: 0,
        }
    }

    /// Commands and Runs share one counter, so no id repeats.
    pub fn new_id(&mut self) -> String {
        self.last_id = self.last_id.saturating_add(1);
        self.last_id.to_string()
    }

    pub fn source(&self, id: &str) -> Option<&OpenSource> {
        self.sources.iter().find(|source| source.id == id)
    }

    pub fn source_mut(&mut self, id: &str) -> Option<&mut OpenSource> {
        self.sources.iter_mut().find(|source| source.id == id)
    }

    /// The source a message of the server is about: one that waits for its resend is not on the server.
    pub fn source_on_server(&self, id: &str) -> Option<&OpenSource> {
        self.source(id)
            .filter(|source| source.send != SendState::AwaitingResend)
    }

    pub fn source_ids(&self) -> Vec<String> {
        self.sources
            .iter()
            .map(|source| source.id.clone())
            .collect()
    }
}
