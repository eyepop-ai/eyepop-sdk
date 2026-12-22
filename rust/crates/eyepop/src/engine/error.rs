use crate::protocol::Cause;
use serde_json::Map;
use std::sync::Arc;

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub(crate) enum ErrorKind {
    InvalidConfig,
    ExchangeFailed,
    ConnectionFailed,
    UpgradeRefused,
    CommandRejected,
    Closed,
}

impl ErrorKind {
    pub fn wire_name(self) -> &'static str {
        match self {
            ErrorKind::InvalidConfig => "invalid_config",
            ErrorKind::ExchangeFailed => "exchange_failed",
            ErrorKind::ConnectionFailed => "connection_failed",
            ErrorKind::UpgradeRefused => "upgrade_refused",
            ErrorKind::CommandRejected => "command_rejected",
            ErrorKind::Closed => "closed",
        }
    }
}

/// The SDK's own failure. The message is for a person and never holds the API key or a token.
#[derive(Debug, Clone, PartialEq, Eq)]
pub(crate) struct Error {
    pub kind: ErrorKind,
    pub message: String,
    pub status: Option<u16>,
    pub close_code: Option<u16>,
    /// The server's error code for a refused command, or its reason for closing the socket.
    pub error_code: Option<String>,
}

impl Error {
    pub fn new(kind: ErrorKind, message: impl Into<String>) -> Error {
        Error {
            kind,
            message: message.into(),
            status: None,
            close_code: None,
            error_code: None,
        }
    }

    pub fn cause(&self) -> Cause {
        Cause {
            kind: self.kind.wire_name().to_string(),
            status: self.status.map(i64::from),
            close_code: self.close_code.map(i64::from),
            error_code: self.error_code.clone(),
            raw: Map::new(),
        }
    }
}

/// The failure of the caller's own upload stream, handed back as the caller raised it.
#[derive(Debug, Clone)]
pub(crate) struct StreamError(pub Arc<dyn std::error::Error + Send + Sync>);

impl PartialEq for StreamError {
    fn eq(&self, other: &StreamError) -> bool {
        Arc::ptr_eq(&self.0, &other.0)
    }
}
