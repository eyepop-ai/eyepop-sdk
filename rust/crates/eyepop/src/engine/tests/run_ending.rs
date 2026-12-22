use super::session::{
    Session, dropped, exchange, live, only, read_answer, read_failure, stream, stream_error,
    upgrade, upload_source, url,
};
use crate::engine::error::StreamError;
use crate::engine::io::{Input, Outcome, ReadExtent, ReadUpload, StreamPosition};
use crate::engine::state::Phase;
use crate::engine::timers::TimerKind;
use crate::protocol::EndMessageReason;
use serde_json::json;

fn reading() -> (Session, String, ReadUpload) {
    let mut session = Session::opened();
    let id = session.set_source(upload_source(stream(None)));
    session.hear(json!({"type": "send", "id": id, "credit": 100}));
    let read = only(session.reads());
    (session, id, read)
}

fn with_failed_stream() -> (Session, String, StreamError) {
    let (mut session, id, read) = reading();
    let cause = stream_error();
    session.feed(read_failure(&read, &cause));
    (session, id, cause)
}

fn assert_stopped(session: &Session, id: &str, outcome: Outcome) {
    assert_eq!(session.ends(id), [EndMessageReason::Stopped]);
    assert_eq!(session.closed_runs(), [(id.to_string(), outcome)]);
}

#[test]
fn a_stream_failure_the_server_answers_with_an_error_ends_the_run_with_the_callers_own_failure() {
    let (mut session, id, cause) = with_failed_stream();

    session.refuse(&id, "no_such_source");

    assert_stopped(&session, &id, Outcome::StreamFailed(cause));
}

#[test]
fn a_source_whose_stream_failed_is_not_sent_again_after_a_reconnect() {
    let (mut session, id, cause) = with_failed_stream();

    session.fail(dropped());
    session.open();

    assert_stopped(&session, &id, Outcome::StreamFailed(cause));
    assert_eq!(only(session.sent())["type"], "setPop");
}

#[test]
fn a_quit_ends_a_run_whose_stream_failed_with_that_failure() {
    let (mut session, id, cause) = with_failed_stream();

    session.feed(Input::Quit);

    assert_eq!(session.closed_runs(), [(id, Outcome::StreamFailed(cause))]);
}

#[test]
fn a_cancel_after_a_stream_failure_wins_over_a_terminal_failure_too() {
    let (mut session, id, _) = with_failed_stream();
    session.cancel(&id);

    session.fail(exchange(401));

    assert_stopped(&session, &id, Outcome::Ended);
}

#[test]
fn a_stream_failure_of_a_read_from_an_earlier_socket_is_dropped() {
    let (mut session, id, read) = reading();
    session.fail(dropped());
    session.open();
    let before = session.state.clone();

    session.feed(read_failure(&read, &stream_error()));

    assert_eq!(session.out, []);
    assert_eq!(session.state, before);
    assert!(!session.state.source(&id).unwrap().is_stopping());
}

#[test]
fn a_stream_failure_of_a_read_of_an_earlier_send_is_dropped() {
    let (mut session, id, stale) = reading();
    session.refuse(&id, "overloaded");
    session.elapse(&TimerKind::Resend(id.clone()));
    session.hear(json!({"type": "send", "id": id, "credit": 100}));
    let fresh = only(session.reads());
    assert_eq!(stale.epoch, fresh.epoch);

    session.feed(read_failure(&stale, &stream_error()));
    assert_eq!(session.out, []);

    session.feed(read_failure(&fresh, &stream_error()));
    assert_eq!(session.sent(), [json!({"type": "stopSource", "id": id})]);
}

#[test]
fn a_stream_failure_is_never_the_last_error() {
    let (mut session, id, _) = with_failed_stream();

    session.hear(json!({"type": "end", "id": id, "reason": "stopped"}));

    assert_eq!(session.closed_runs().len(), 1);
    assert_eq!(session.state.diagnostics.last_error, None);
}

#[test]
fn a_stopping_finite_source_met_by_the_give_up_limit_ends_for_its_own_reason() {
    let (mut session, failed, cause) = with_failed_stream();
    let cancelled = session.set_source(url());
    session.set_source(live(url()));
    session.cancel(&cancelled);
    session.fail(dropped());

    session.advance(15 * 60).fail(upgrade(None));

    assert_eq!(
        session.closed_runs(),
        [
            (failed, Outcome::StreamFailed(cause)),
            (cancelled.clone(), Outcome::Ended)
        ]
    );
    assert_eq!(session.ends(&cancelled), [EndMessageReason::Stopped]);
    assert_ne!(session.state.phase, Phase::Idle);
}

#[test]
fn a_late_answer_to_a_whole_read_that_was_cancelled_sends_nothing() {
    let mut session = Session::opened();
    let id = session.set_source(upload_source(stream(Some(10))));
    let read = only(session.reads());
    assert_eq!(read.extent, ReadExtent::Whole(10));
    session.cancel(&id);

    session.feed(read_answer(&read, vec![0; 10], StreamPosition::AtEnd));

    assert_eq!(session.out, []);
}
