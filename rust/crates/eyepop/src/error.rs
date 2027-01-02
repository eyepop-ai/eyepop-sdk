use std::sync::Arc;
use std::time::Duration;
use std::{error, fmt};

use crate::ErrorCode;

type Cause = Arc<dyn error::Error + Send + Sync>;

#[derive(Debug, Clone)]
#[non_exhaustive]
pub struct Error {
    pub code: ErrorCode,
    pub message: String,
    status: Option<u16>,
    retry_after_seconds: u32,
    source: Option<Cause>,
}

impl Error {
    pub(crate) fn new(code: ErrorCode, message: String) -> Self {
        Self {
            code,
            message,
            status: None,
            retry_after_seconds: 0,
            source: None,
        }
    }

    pub(crate) fn own(code: ErrorCode) -> Self {
        let message = own_message(&code);
        Self::new(code, message)
    }

    pub(crate) fn answered_with(self, status: u16) -> Self {
        Self {
            status: Some(status),
            ..self
        }
    }

    pub(crate) fn asking_to_wait(self, retry_after_seconds: u32) -> Self {
        Self {
            retry_after_seconds,
            ..self
        }
    }

    pub(crate) fn retry_after(&self) -> Duration {
        Duration::from_secs(self.retry_after_seconds.into())
    }

    pub(crate) fn refuses_the_token(&self) -> bool {
        self.status == Some(401)
    }

    pub(crate) fn caused_by(self, cause: impl error::Error + Send + Sync + 'static) -> Self {
        let shared_cause = Arc::new(cause);
        Self {
            source: Some(shared_cause),
            ..self
        }
    }
}

fn own_message(code: &ErrorCode) -> String {
    let message = match code {
        ErrorCode::MissingApiKey => "Set EYEPOP_API_KEY, or set api_key or jwt in Config.",
        ErrorCode::Unauthorized => "EyePop does not accept this API key or JWT.",
        ErrorCode::ConnectionFailed => "Could not reach EyePop. Check the network connection.",
        ErrorCode::TimedOut => "EyePop took too long to answer. Try again.",
        ErrorCode::UnexpectedAnswer => "EyePop sent an answer that the SDK does not understand.",
        other => return format!("EyePop answered with {other}."),
    };
    message.to_owned()
}

impl fmt::Display for Error {
    fn fmt(&self, formatter: &mut fmt::Formatter) -> fmt::Result {
        formatter.write_str(&self.message)
    }
}

impl error::Error for Error {
    fn source(&self) -> Option<&(dyn error::Error + 'static)> {
        let cause = self.source.as_deref()?;
        Some(cause)
    }
}
