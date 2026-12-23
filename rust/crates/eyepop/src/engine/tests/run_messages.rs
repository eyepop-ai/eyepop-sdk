use super::fixtures::json;
use crate::engine::error::{Error, ErrorKind};
use crate::engine::run_messages::{RetryCause, queued, reconnected, reconnecting, retrying};
use crate::protocol::RetryingMessageReason;
use std::time::Duration;

#[test]
fn each_run_message_writes_the_example_json() {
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
    let after = Duration::from_millis;

    for (file, message) in [
        ("queued-behind-two", queued(3, 5).to_json()),
        ("reconnected-new-socket", reconnected().to_json()),
        (
            "reconnecting-close-code",
            reconnecting(&close, 3, after(4000)).to_json(),
        ),
        (
            "reconnecting-server-reason",
            reconnecting(&with_reason, 1, after(0)).to_json(),
        ),
        (
            "reconnecting-status",
            reconnecting(&refused, 2, after(1500)).to_json(),
        ),
        ("retrying-eos", retrying(eos, 1, after(500)).to_json()),
        ("retrying-error", retrying(error, 3, after(4000)).to_json()),
        (
            "retrying-overloaded",
            retrying(overloaded, 2, after(1500)).to_json(),
        ),
    ] {
        let example = json(&format!("test-data/sdk/valid/{file}.json"));
        assert_eq!(message, example, "{file}");
    }
}
