use std::time::Duration;

/// A series of failures: what the backoff and the give-up limit count. Only a healthy period ends it, not a socket that opened.
#[derive(Debug, Clone, Default, PartialEq, Eq)]
pub(crate) struct ReconnectSeries {
    pub attempt: u32,
    pub reconnecting_since: Option<Duration>,
    /// None while a source waits to be sent again.
    pub healthy_since: Option<Duration>,
    pub after_failure: bool,
    pub upgrade_retried: bool,
}

impl ReconnectSeries {
    pub fn begin(now: Duration) -> ReconnectSeries {
        ReconnectSeries {
            reconnecting_since: Some(now),
            ..ReconnectSeries::default()
        }
    }

    pub fn opened(&mut self, now: Duration) {
        self.healthy_since = Some(now);
        self.upgrade_retried = false;
    }

    pub fn failed(&mut self, attempt: u32, since: Duration) {
        self.attempt = attempt.saturating_add(1);
        self.reconnecting_since = Some(since);
        self.after_failure = true;
    }

    /// The healthy time starts again when the resend goes out, not while it waits.
    pub fn resend_scheduled(&mut self, attempt: u32, since: Duration) {
        self.attempt = attempt.saturating_add(1);
        self.reconnecting_since = Some(since);
        self.healthy_since = None;
    }

    /// The attempt a failure on an open socket counts as.
    pub fn attempt_when_open(&self, now: Duration, healthy_duration: Duration) -> u32 {
        match self.healthy_since {
            Some(since) if now.saturating_sub(since) >= healthy_duration => 0,
            _ => self.attempt,
        }
    }
}
