//! The messages of a Run that the SDK makes itself.

use super::error::Error;
use crate::protocol::{
    EndMessage, EndMessageReason, QueuedMessage, ReconnectedMessage, ReconnectingMessage,
    RetryingMessage, RetryingMessageReason, RunMessage,
};
use serde_json::Map;
use std::time::Duration;

pub(super) fn queued(position: usize, waiting: usize) -> RunMessage {
    RunMessage::QueuedMessage(QueuedMessage {
        position: i64::try_from(position).unwrap_or(i64::MAX),
        waiting: i64::try_from(waiting).unwrap_or(i64::MAX),
        raw: Map::new(),
    })
}

/// Why a source is sent again, with what the server said about it.
#[derive(Debug, Clone)]
pub(super) struct RetryCause {
    pub reason: RetryingMessageReason,
    pub error_code: Option<String>,
    pub message: Option<String>,
}

/// The attempt counts from 1.
pub(super) fn retrying(cause: RetryCause, attempt: u32, delay: Duration) -> RunMessage {
    RunMessage::RetryingMessage(RetryingMessage {
        reason: cause.reason,
        attempt: i64::from(attempt),
        delay: i64::try_from(delay.as_millis()).unwrap_or(i64::MAX),
        error_code: cause.error_code,
        message: cause.message,
        raw: Map::new(),
    })
}

/// The attempt counts from 1.
pub(super) fn reconnecting(cause: &Error, attempt: u32, delay: Duration) -> RunMessage {
    RunMessage::ReconnectingMessage(ReconnectingMessage {
        cause: cause.cause(),
        attempt: i64::from(attempt),
        delay: i64::try_from(delay.as_millis()).unwrap_or(i64::MAX),
        raw: Map::new(),
    })
}

pub(super) fn reconnected() -> RunMessage {
    RunMessage::ReconnectedMessage(ReconnectedMessage { raw: Map::new() })
}

pub(super) fn end(run_id: &str, reason: EndMessageReason) -> RunMessage {
    RunMessage::EndMessage(EndMessage {
        id: run_id.to_string(),
        reason,
        message: None,
        milli_compute_units: None,
        raw: Map::new(),
    })
}
