use super::error::Error;

/// What `status()` reports beside the phase.
#[derive(Debug, Clone, Default, PartialEq, Eq)]
pub(crate) struct Diagnostics {
    pub reconnects: u64,
    pub malformed: u64,
    pub last_malformed: Option<String>,
    pub last_error: Option<Error>,
}

impl Diagnostics {
    pub fn frame_skipped(&mut self, reason: String) {
        self.malformed = self.malformed.saturating_add(1);
        self.last_malformed = Some(reason);
    }

    pub fn reconnecting(&mut self, cause: Error) {
        self.reconnects = self.reconnects.saturating_add(1);
        self.last_error = Some(cause);
    }

    pub fn failed(&mut self, error: Error) {
        self.last_error = Some(error);
    }
}
