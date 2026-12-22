use super::settings::Settings;
use std::time::Duration;

/// The clock of a wait for a frame. Time the shell spends not reading does not count.
#[derive(Debug, Clone, Default, PartialEq, Eq)]
pub(crate) struct Liveness {
    pub waiting_since: Option<Duration>,
    pub pinged: bool,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub(crate) enum Look {
    NobodyWaits,
    Quiet { look_again: Duration },
    PingNow { look_again: Duration },
    Silent,
}

impl Liveness {
    pub fn start(&mut self, now: Duration) {
        *self = Liveness {
            waiting_since: Some(now),
            pinged: false,
        };
    }

    pub fn stop(&mut self) {
        *self = Liveness::default();
    }

    /// Pings half-way, because the transport answers the server's own pings unseen.
    pub fn look(&mut self, now: Duration, settings: &Settings) -> Look {
        let Some(since) = self.waiting_since else {
            return Look::NobodyWaits;
        };
        let quiet = now.saturating_sub(since);
        let window = settings.liveness_window;
        let half = settings.half_liveness_window();
        if quiet >= window {
            Look::Silent
        } else if self.pinged {
            Look::Quiet {
                look_again: window.saturating_sub(quiet),
            }
        } else if quiet >= half {
            self.pinged = true;
            Look::PingNow {
                look_again: window.saturating_sub(quiet),
            }
        } else {
            Look::Quiet {
                look_again: half.saturating_sub(quiet),
            }
        }
    }
}
