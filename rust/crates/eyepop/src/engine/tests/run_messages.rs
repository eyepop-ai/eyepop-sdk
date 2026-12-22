use super::fixtures::json;
use crate::engine::error::{Error, ErrorKind};
use crate::engine::run_messages::{RetryCause, queued, reconnected, reconnecting, retrying};
use crate::protocol::RetryingMessageReason;
use std::time::Duration;

#[test]
fn a_queued_message_writes_the_example_json() {
    assert_eq!(
        queued(3, 5).to_json(),
        json("examples/sdk/valid/queued-behind-two.json")
    );
}

#[test]
fn a_reconnected_message_writes_the_example_json() {
    assert_eq!(
        reconnected().to_json(),
        json("examples/sdk/valid/reconnected-new-socket.json")
    );
}

#[test]
fn a_reconnecting_message_writes_the_example_json() {
    let close = Error {
        close_code: Some(1001),
        ..Error::new(ErrorKind::Closed, "unused")
    };
    let with_reason = Error {
        close_code: Some(1011),
        error_code: Some("overloaded".to_string()),
        ..Error::new(ErrorKind::Closed, "unused")
    };
    let refused = Error {
        status: Some(503),
        ..Error::new(ErrorKind::UpgradeRefused, "unused")
    };

    for (file, cause, attempt, delay) in [
        ("reconnecting-close-code", close, 3, 4000),
        ("reconnecting-server-reason", with_reason, 1, 0),
        ("reconnecting-status", refused, 2, 1500),
    ] {
        let message = reconnecting(&cause, attempt, Duration::from_millis(delay));
        assert_eq!(
            message.to_json(),
            json(&format!("examples/sdk/valid/{file}.json")),
            "{file}"
        );
    }
}

#[test]
fn a_retrying_message_writes_the_example_json() {
    let cause = |reason, error_code: Option<&str>, message: Option<&str>| RetryCause {
        reason,
        error_code: error_code.map(str::to_string),
        message: message.map(str::to_string),
    };
    let eos = cause(RetryingMessageReason::Eos, None, None);
    let text = Some("could not connect to the stream");
    let error = cause(RetryingMessageReason::Error, None, text);
    let overloaded = cause(
        RetryingMessageReason::Overloaded,
        Some("overloaded"),
        Some("busy"),
    );

    for (file, cause, attempt, delay) in [
        ("retrying-eos", eos, 1, 500),
        ("retrying-error", error, 3, 4000),
        ("retrying-overloaded", overloaded, 2, 1500),
    ] {
        let message = retrying(cause, attempt, Duration::from_millis(delay));
        assert_eq!(
            message.to_json(),
            json(&format!("examples/sdk/valid/{file}.json")),
            "{file}"
        );
    }
}
