use super::config::ResolvedConfig;
use std::time::Duration;

#[derive(Debug, Clone, PartialEq)]
pub(crate) struct Settings {
    pub initial_delay: Duration,
    pub cap_delay: Duration,
    pub healthy_duration: Duration,
    pub give_up_duration: Duration,
    pub waiting_limit: usize,
    pub wait_bound: Duration,
    pub token_margin: Duration,
    pub liveness_window: Duration,
}

impl Settings {
    /// The one limit is both values: time spent reconnecting counts towards the wait bound.
    pub fn from_config(config: &ResolvedConfig) -> Self {
        Settings {
            give_up_duration: config.give_up_after,
            wait_bound: config.give_up_after,
            ..Settings::default()
        }
    }

    pub fn half_liveness_window(&self) -> Duration {
        self.liveness_window.checked_div(2).unwrap_or_default()
    }
}

impl Default for Settings {
    fn default() -> Self {
        Settings {
            initial_delay: Duration::from_secs(1),
            cap_delay: Duration::from_secs(60),
            healthy_duration: Duration::from_secs(30),
            give_up_duration: Duration::from_secs(15 * 60),
            // The server's own limit on open sources.
            waiting_limit: 256,
            wait_bound: Duration::from_secs(15 * 60),
            token_margin: Duration::from_secs(60),
            liveness_window: Duration::from_secs(60),
        }
    }
}
