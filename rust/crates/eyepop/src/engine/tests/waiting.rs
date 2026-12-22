use super::session::{Session, dropped, preempting, url};
use crate::engine::settings::Settings;
use crate::engine::timers::TimerKind;
use crate::protocol::EndMessageReason;
use serde_json::json;
use std::time::Duration;

fn is_sent(session: &Session, id: &str) -> bool {
    session
        .sent()
        .iter()
        .any(|command| command["type"] == "setSource" && command["id"] == json!(id))
}

fn head_being_sent_with_one_behind_it() -> (Session, String, String) {
    let mut session = Session::opened();
    let head = session.set_source(url());
    session.refuse(&head, "queue_full");
    let behind = session.set_source(url());
    session.advance(10).elapse(&TimerKind::Waiting);
    assert!(session.state.waiting.is_probe(&head));
    (session, head, behind)
}

#[test]
fn the_list_holds_256_sources_and_a_finite_one_waits_15_minutes_by_default() {
    let settings = Settings::default();

    assert_eq!(settings.waiting_limit, 256);
    assert_eq!(settings.wait_bound, Duration::from_mins(15));
}

#[test]
fn a_source_sent_again_that_is_cancelled_and_ends_unanswered_lets_the_head_go() {
    let mut session = Session::opened();
    let resent = session.set_source(url());
    let waiter = session.set_source(url());
    session.refuse(&waiter, "queue_full");
    session.fail(dropped());
    session.open();
    assert!(is_sent(&session, &resent) && !is_sent(&session, &waiter));
    session.cancel(&resent);

    session.hear(json!({"type": "end", "id": resent, "reason": "stopped"}));

    assert!(is_sent(&session, &waiter));
}

#[test]
fn a_refusal_of_a_source_behind_the_head_being_sent_changes_nothing() {
    let (mut session, _, behind) = head_being_sent_with_one_behind_it();
    let before = session.state.clone();

    session.refuse(&behind, "queue_full");

    assert_eq!(session.out, []);
    assert_eq!(session.state, before);
}

#[test]
fn a_preempting_source_ends_a_cancelled_waiter_as_stopped_not_preempted() {
    let (mut session, head, behind) = head_being_sent_with_one_behind_it();
    session.cancel(&head);

    session.set_source(preempting(url()));

    assert_eq!(session.ends(&head), [EndMessageReason::Stopped]);
    assert_eq!(session.ends(&behind), [EndMessageReason::Preempted]);
    let closed: Vec<String> = session
        .closed_runs()
        .into_iter()
        .map(|(id, _)| id)
        .collect();
    assert_eq!(closed, [head, behind]);
}

#[test]
fn a_head_that_was_being_sent_when_the_socket_dropped_waits_again() {
    let (mut session, head, _) = head_being_sent_with_one_behind_it();

    session.fail(dropped());

    assert_eq!(session.state.waiting.probe, None);
    assert!(session.state.waiting.contains(&head));
}
