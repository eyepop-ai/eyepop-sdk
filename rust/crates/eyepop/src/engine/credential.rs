use super::io::TokenUse;
use std::time::{Duration, SystemTime};

/// When the token expires. The token itself stays in the shell.
#[derive(Debug, Clone, Default, PartialEq, Eq)]
pub(crate) struct Credential {
    pub expires_at: Option<SystemTime>,
    /// A failure demanded a new token, so every connect exchanges until one arrives.
    pub exchange_owed: bool,
}

impl Credential {
    pub fn exchanged(&mut self, expires_at: SystemTime) {
        *self = Credential {
            expires_at: Some(expires_at),
            exchange_owed: false,
        };
    }

    pub fn token_for_connect(&self, now: SystemTime, margin: Duration) -> TokenUse {
        let left = self
            .expires_at
            .and_then(|expires| expires.duration_since(now).ok());
        match left {
            Some(left) if left >= margin && !self.exchange_owed => TokenUse::Held,
            _ => TokenUse::Exchange,
        }
    }
}
