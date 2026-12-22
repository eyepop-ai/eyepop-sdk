use super::session::{Session, closed, dropped, url};
use crate::engine::error::ErrorKind;
use crate::engine::io::Input;
use crate::engine::state::Phase;
use serde_json::json;

#[test]
fn a_failure_that_is_not_retried_is_not_a_reconnect() {
    let mut session = Session::opened();
    session.set_source(url());

    session.fail(closed(1008, Some("unexpected_bytes")));

    assert_eq!(session.state.diagnostics.reconnects, 0);
}

#[test]
fn a_malformed_frame_is_counted_with_its_reason_and_the_socket_stays_open() {
    let mut session = Session::opened();

    session.malformed("not JSON");
    session.malformed("missing id");

    assert_eq!(session.out, []);
    assert_eq!(session.state.diagnostics.malformed, 2);
    assert_eq!(
        session.state.diagnostics.last_malformed.as_deref(),
        Some("missing id")
    );
    assert_eq!(session.state.phase, Phase::Open);
}

#[test]
fn a_malformed_frame_that_arrives_after_its_socket_failed_is_not_counted() {
    let mut session = Session::opened();
    session.fail(dropped());

    session.malformed("late");

    assert_eq!(session.state.diagnostics.malformed, 0);
}

#[test]
fn the_error_a_run_ends_with_stays_the_last_error_when_another_run_ends_normally() {
    let mut session = Session::opened();
    let refused = session.set_source(url());
    let finished = session.set_source(url());
    session.refuse(&refused, "invalid_request");

    session.hear(json!({"type": "end", "id": finished, "reason": "eos"}));

    assert_eq!(
        session.last_error().error_code.as_deref(),
        Some("invalid_request")
    );
}

#[test]
fn a_command_or_source_refused_after_close_makes_closed_the_last_error() {
    for input in [Input::Ping, Input::SetSource(url())] {
        let mut session = Session::opened();
        session.feed(Input::Quit);

        session.feed(input);

        assert_eq!(session.last_error().kind, ErrorKind::Closed);
    }
}
