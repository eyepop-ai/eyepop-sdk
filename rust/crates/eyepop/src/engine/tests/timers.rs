use super::session::{Session, closed, dropped, live, url};
use crate::engine::io::{Input, Output};
use crate::engine::state::Phase;
use crate::engine::timers::{TimerId, TimerKind};

fn waiting_to_resend() -> (Session, TimerKind) {
    let mut session = Session::opened();
    let id = session.set_source(url());
    session.refuse(&id, "overloaded");
    (session, TimerKind::Resend(id))
}

fn backing_off() -> (Session, TimerId) {
    let mut session = Session::opened();
    session.set_source(live(url()));
    session.fail(dropped());
    let timer = session.timer(&TimerKind::Backoff).unwrap();
    (session, timer)
}

#[test]
fn a_timer_armed_again_gets_an_id_of_its_own() {
    let (mut session, resend) = waiting_to_resend();
    let first = session.timer(&resend);
    session.elapse(&resend);

    let TimerKind::Resend(id) = &resend else {
        unreachable!()
    };
    session.refuse(id, "overloaded");

    assert_ne!(session.timer(&resend), first);
}

#[test]
fn a_run_out_of_a_timer_the_state_does_not_hold_changes_nothing() {
    let (mut session, _) = waiting_to_resend();
    let before = session.state.clone();

    session.feed(Input::Elapsed(TimerId(999)));

    assert_eq!(session.out, []);
    assert_eq!(session.state, before);
}

#[test]
fn a_quit_and_a_terminal_failure_cancel_the_timer_of_a_resend() {
    let (session, resend) = waiting_to_resend();
    let timer = session.timer(&resend).unwrap();
    let (mut quit, mut failed) = (session.clone(), session);

    quit.feed(Input::Quit);
    failed.fail(closed(1008, Some("unexpected_bytes")));

    for session in [quit, failed] {
        assert!(session.out.contains(&Output::CancelTimer(timer)));
        assert_eq!(session.state.timers.armed(), []);
    }
}

#[test]
fn a_quit_while_backing_off_cancels_the_timer_and_a_late_run_out_connects_nothing() {
    let (mut session, timer) = backing_off();
    session.feed(Input::Quit);
    assert!(session.out.contains(&Output::CancelTimer(timer)));

    session.feed(Input::Elapsed(timer));

    assert_eq!(session.out, []);
    assert_eq!(session.state.phase, Phase::Closed);
}

#[test]
fn a_backoff_that_runs_out_twice_asks_for_one_connect() {
    let (mut session, timer) = backing_off();
    session.feed(Input::Elapsed(timer));
    assert_eq!(session.connects().len(), 1);

    session.feed(Input::Elapsed(timer));

    assert_eq!(session.out, []);
}
