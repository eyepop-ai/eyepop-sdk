use super::error::{Error, ErrorKind};
use std::time::Duration;

#[derive(Debug, Clone, PartialEq, Eq)]
pub(crate) enum Failure {
    /// No status: the exchange could not connect.
    Exchange {
        status: Option<u16>,
        retry_after: Option<Duration>,
    },
    /// No status: the socket could not connect.
    Upgrade {
        status: Option<u16>,
        retry_after: Option<Duration>,
    },
    /// No code: the socket dropped without a close frame.
    SocketClosed {
        code: Option<u16>,
        reason: Option<String>,
    },
    Unexpected,
    Silent,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub(crate) enum TokenRefusal {
    Expired,
    /// The upgrade was refused, which allows one retry only.
    AtUpgrade,
}

#[derive(Debug, Clone, PartialEq, Eq)]
pub(crate) enum Verdict {
    Retry {
        cause: Error,
        floor: Option<Duration>,
    },
    RetryWithNewToken {
        cause: Error,
        refusal: TokenRefusal,
    },
    Terminal(Error),
    PopStopped(Error),
    Idle,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub(crate) struct Facts {
    pub pop_pending: bool,
    pub upgrade_retried: bool,
    pub has_work: bool,
}

/// The pipeline API does not mark errors retryable, so this decides.
pub(crate) fn classify(failure: Failure, facts: Facts) -> Verdict {
    match failure {
        Failure::Exchange {
            status: Some(status),
            retry_after,
        } => {
            let cause = with_status(
                ErrorKind::ExchangeFailed,
                "the token exchange failed",
                status,
            );
            if retryable(status) {
                Verdict::Retry {
                    cause,
                    floor: retry_after,
                }
            } else {
                Verdict::Terminal(cause)
            }
        }
        Failure::Upgrade {
            status: Some(status),
            retry_after,
        } => {
            let cause = with_status(
                ErrorKind::UpgradeRefused,
                "the socket upgrade was refused",
                status,
            );
            match status {
                401 | 403 if !facts.upgrade_retried => Verdict::RetryWithNewToken {
                    cause,
                    refusal: TokenRefusal::AtUpgrade,
                },
                _ if retryable(status) => Verdict::Retry {
                    cause,
                    floor: retry_after,
                },
                _ => Verdict::Terminal(cause),
            }
        }
        Failure::SocketClosed {
            code: Some(code),
            reason,
        } => classify_close(code, reason, facts),
        Failure::Exchange { status: None, .. } => {
            connection_failed("the token exchange could not connect")
        }
        Failure::Upgrade { status: None, .. } => connection_failed("the socket could not connect"),
        Failure::SocketClosed { code: None, .. } => connection_failed("the socket dropped"),
        Failure::Unexpected => connection_failed("the transport failed unexpectedly"),
        Failure::Silent => connection_failed("the socket went silent"),
    }
}

fn classify_close(code: u16, reason: Option<String>, facts: Facts) -> Verdict {
    let cause = Error {
        close_code: Some(code),
        error_code: reason.clone(),
        ..Error::new(ErrorKind::Closed, "the socket closed")
    };
    match (code, reason.as_deref()) {
        (1011, Some("pipeline_stopped")) if facts.pop_pending => Verdict::PopStopped(cause),
        (1008, Some("credential_expired")) => Verdict::RetryWithNewToken {
            cause,
            refusal: TokenRefusal::Expired,
        },
        // The SDK broke the upload protocol, so sending the upload again would break it again.
        (1008, Some("unexpected_bytes" | "credit_exceeded")) | (1009, _) => {
            Verdict::Terminal(cause)
        }
        (1000, Some("idle")) if !facts.has_work => Verdict::Idle,
        _ => Verdict::Retry { cause, floor: None },
    }
}

fn retryable(status: u16) -> bool {
    status == 429 || status >= 500
}

fn with_status(kind: ErrorKind, message: &str, status: u16) -> Error {
    Error {
        status: Some(status),
        ..Error::new(kind, message)
    }
}

fn connection_failed(message: &str) -> Verdict {
    Verdict::Retry {
        cause: Error::new(ErrorKind::ConnectionFailed, message),
        floor: None,
    }
}
