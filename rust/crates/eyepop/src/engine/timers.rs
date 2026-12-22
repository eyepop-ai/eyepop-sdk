use super::io::Output;
use std::time::Duration;

#[derive(Debug, Clone, Copy, PartialEq, Eq, Hash)]
pub(crate) struct TimerId(pub u64);

#[derive(Debug, Clone, PartialEq, Eq)]
pub(crate) enum TimerKind {
    /// The wait before a reconnect opens its socket.
    Backoff,
    Liveness,
    /// The backoff before the head of the waiting list is sent again.
    Waiting,
    /// The delay before the source with this id is sent again.
    Resend(String),
}

#[derive(Debug, Clone, PartialEq, Eq)]
pub(crate) struct ArmedTimer {
    pub id: TimerId,
    pub kind: TimerKind,
}

/// The timers the core armed. One that runs out and is not here is stale.
#[derive(Debug, Clone, Default, PartialEq, Eq)]
pub(crate) struct Timers {
    armed: Vec<ArmedTimer>,
    last_id: u64,
}

impl Timers {
    pub fn armed(&self) -> &[ArmedTimer] {
        &self.armed
    }

    pub fn is_armed(&self, kind: &TimerKind) -> bool {
        self.armed.iter().any(|timer| timer.kind == *kind)
    }

    pub fn arm(&mut self, kind: TimerKind, delay: Duration) -> Output {
        self.last_id = self.last_id.saturating_add(1);
        let id = TimerId(self.last_id);
        self.armed.push(ArmedTimer { id, kind });
        Output::StartTimer { id, delay }
    }

    pub fn cancel(&mut self, kind: &TimerKind) -> Option<Output> {
        let position = self.armed.iter().position(|timer| timer.kind == *kind)?;
        Some(Output::CancelTimer(self.armed.remove(position).id))
    }

    pub fn cancel_all(&mut self) -> impl Iterator<Item = Output> {
        std::mem::take(&mut self.armed)
            .into_iter()
            .map(|timer| Output::CancelTimer(timer.id))
    }

    /// Forgets the timer that ran out and says what it was for.
    pub fn elapse(&mut self, id: TimerId) -> Option<TimerKind> {
        let position = self.armed.iter().position(|timer| timer.id == id)?;
        Some(self.armed.remove(position).kind)
    }
}
