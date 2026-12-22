use super::session::{Session, closed, dropped, live, only, preempting, url};
use crate::engine::io::Outcome;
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

/// A live waiter behind a refused head, with the timer of its resend armed by an `end` from the server.
fn waiter_with_a_resend_due() -> (Session, String, String) {
    let mut session = Session::opened();
    let head = session.set_source(url());
    session.refuse(&head, "queue_full");
    let waiter = session.set_source(live(url()));
    session.hear(json!({"type": "end", "id": waiter, "reason": "error"}));
    (session, head, waiter)
}

#[test]
fn a_waiter_sent_as_the_head_before_its_resend_is_due_is_not_sent_again() {
    let (mut session, head, waiter) = waiter_with_a_resend_due();
    session.cancel(&head);
    session.elapse(&TimerKind::Waiting);
    assert!(is_sent(&session, &waiter));
    let healthy_since = session.state.series.healthy_since;

    session.advance(5).elapse(&TimerKind::Resend(waiter));

    assert_eq!(session.out, []);
    assert_eq!(session.state.series.healthy_since, healthy_since);
}

#[test]
fn a_waiter_behind_the_head_is_sent_in_its_turn_not_when_its_resend_is_due() {
    let (mut session, head, waiter) = waiter_with_a_resend_due();
    session.elapse(&TimerKind::Resend(waiter.clone()));
    assert_eq!(session.out, []);

    session.cancel(&head);
    session.elapse(&TimerKind::Waiting);

    assert!(is_sent(&session, &waiter));
}

#[test]
fn the_head_being_sent_does_not_end_at_the_wait_bound() {
    let (mut session, head, _) = head_being_sent_with_one_behind_it();

    session.advance(15 * 60).ping();

    assert!(session.state.source(&head).is_some());
    assert!(session.state.waiting.is_probe(&head));
}

#[test]
fn a_waiter_at_the_wait_bound_ends_at_the_next_step_whatever_it_is() {
    let (mut session, _, behind) = head_being_sent_with_one_behind_it();
    assert!(!session.state.timers.is_armed(&TimerKind::Waiting));

    session.advance(15 * 60).ping();

    let (run_id, outcome) = only(session.closed_runs());
    assert_eq!(run_id, behind);
    assert!(
        matches!(outcome, Outcome::Failed(error) if error.error.as_deref() == Some("queue_full"))
    );
}

#[test]
fn a_source_set_after_the_pipeline_went_idle_does_not_wait_behind_the_old_list() {
    let (mut session, _, _) = head_being_sent_with_one_behind_it();
    session.fail(closed(1009, Some("message_too_big")));

    let id = session.set_source(url());
    session.open();

    assert!(is_sent(&session, &id));
}

#[test]
fn a_source_that_came_back_in_an_earlier_connect_waits_behind_one_that_comes_back_now() {
    let mut session = Session::opened();
    let earlier = session.set_source(url());
    let now = session.set_source(url());
    for id in [&earlier, &now] {
        session.hear(json!({"type": "result", "id": id}));
    }
    session.fail(dropped());
    session.open();
    session.refuse(&earlier, "queue_full");
    session.fail(dropped());
    session.open();

    session.refuse(&now, "queue_full");

    let order: Vec<&String> = session
        .state
        .waiting
        .waiters
        .iter()
        .map(|w| &w.id)
        .collect();
    assert_eq!(order, [&now, &earlier]);
}
