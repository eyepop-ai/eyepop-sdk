//! The backoff, the healthy period and the give-up limit over a series of failures.

use super::session::{Session, closed, dropped, live, only, upgrade, url};
use crate::engine::io::{Output, Report, TokenUse};
use crate::engine::state::Phase;
use crate::engine::supervision::Failure;
use crate::engine::timers::TimerKind;
use std::time::Duration;

fn session() -> Session {
    let mut session = Session::opened();
    session.random = 1.0;
    session
}

fn with_live_run() -> Session {
    let mut session = session();
    session.set_source(live(url()));
    session
}

fn assert_backs_off(session: &Session, seconds: u64) {
    assert_eq!(
        session.delay(&TimerKind::Backoff),
        Some(Duration::from_secs(seconds))
    );
}

#[test]
fn only_a_socket_open_for_the_healthy_period_starts_the_backoff_again() {
    for (seconds_open, backoff) in [(29, 4), (30, 1)] {
        let mut session = session();
        session.fail(dropped());
        session.fail(upgrade(None));
        session.open();

        session.advance(seconds_open).fail(dropped());

        assert_backs_off(&session, backoff);
    }
}

#[test]
fn a_reconnect_at_once_is_for_the_first_failure_of_a_series() {
    for (seconds_open, at_once) in [(2, false), (31, true)] {
        let mut session = with_live_run();
        let expired = closed(1008, Some("credential_expired"));
        session.fail(expired.clone());
        assert_eq!(session.connects(), [TokenUse::Exchange]);
        session.open();

        session.advance(seconds_open).fail(expired);

        assert_eq!(!session.connects().is_empty(), at_once);
        assert!(session.state.credential.exchange_owed);
    }
}

#[test]
fn a_socket_that_opens_and_fails_again_and_again_still_reaches_the_give_up_limit() {
    let mut session = session();
    let id = session.set_source(url());
    for _ in 0..60 {
        session.advance(5).fail(dropped());
        if session.state.phase == Phase::Idle {
            break;
        }
        session.advance(54).open();
    }

    assert_eq!(only(session.closed_runs()).0, id);
}

#[test]
fn a_healthy_period_starts_the_give_up_clock_again() {
    let mut session = session();
    session.set_source(url());
    session.fail(dropped());
    session.open();

    session.advance(16 * 60).fail(dropped());

    assert_eq!(session.closed_runs(), []);
}

#[test]
fn cancelling_a_source_that_waits_for_its_resend_starts_the_healthy_clock_again() {
    let mut session = session();
    let cancelled = session.set_source(url());
    session.set_source(url());
    session.advance(1).refuse(&cancelled, "overloaded");
    session.cancel(&cancelled);

    session.advance(16 * 60).fail(dropped());

    assert_eq!(session.closed_runs(), []);
    assert_backs_off(&session, 1);
}

#[test]
fn cancelling_any_other_source_does_not_touch_the_healthy_clock() {
    let mut session = with_live_run();
    let id = session.state.sources[0].id.clone();
    session.fail(dropped());
    let before = session.state.series.clone();

    session.advance(5).cancel(&id);

    assert_eq!(session.state.series, before);
}

#[test]
fn the_healthy_time_starts_when_a_resend_goes_out() {
    let mut session = session();
    let id = session.set_source(url());
    session.advance(1).refuse(&id, "overloaded");
    session.advance(1).elapse(&TimerKind::Resend(id));

    session.advance(31).fail(dropped());

    assert_backs_off(&session, 1);
}

#[test]
fn the_wait_for_a_resend_is_not_healthy_time() {
    let mut session = session();
    let first = session.set_source(url());
    let second = session.set_source(url());
    session.advance(40).refuse(&first, "overloaded");
    assert_eq!(
        session.delay(&TimerKind::Resend(first)),
        Some(Duration::from_secs(1))
    );

    session.advance(40).refuse(&second, "overloaded");

    assert_eq!(
        session.delay(&TimerKind::Resend(second)),
        Some(Duration::from_secs(2))
    );
}

#[test]
fn a_retry_after_is_the_least_wait_and_is_capped() {
    for (asked, waited) in [(30, 30), (6 * 60 * 60, 60)] {
        let retry_after = Some(Duration::from_secs(asked));
        let status = Some(503);
        for failure in [
            Failure::Upgrade {
                status,
                retry_after,
            },
            Failure::Exchange {
                status,
                retry_after,
            },
        ] {
            let mut session = with_live_run();
            session.random = 0.0;

            session.fail(failure);

            assert_backs_off(&session, waited);
        }
    }
}

#[test]
fn a_second_refusal_of_the_upgrade_is_terminal_even_after_a_backoff() {
    let mut session = with_live_run();
    session.fail(upgrade(503));
    session.fail(upgrade(401));
    assert_backs_off(&session, 2);

    session.fail(upgrade(403));

    assert_eq!(session.state.phase, Phase::Idle);
}

#[test]
fn a_socket_that_opened_gives_the_next_refusal_of_the_upgrade_its_retry_back() {
    let mut session = with_live_run();
    session.fail(upgrade(401));
    session.open();
    session.fail(dropped());

    session.fail(upgrade(401));

    assert_eq!(session.state.phase, Phase::BackingOff);
}

#[test]
fn a_connect_from_idle_gives_a_refusal_of_the_upgrade_its_retry_back() {
    let mut session = Session::new();
    session.ping();
    session.fail(upgrade(401));
    session.fail(upgrade(401));
    assert_eq!(session.state.phase, Phase::Idle);
    session.ping();

    session.fail(upgrade(401));

    assert_eq!(session.connects(), [TokenUse::Exchange]);
}

#[test]
fn a_retry_with_no_delay_connects_at_once_and_arms_nothing() {
    let mut session = with_live_run();
    session.random = 0.0;

    session.fail(dropped());

    assert_eq!(session.connects().len(), 1);
    assert_eq!(session.state.timers.armed(), []);
}

#[test]
fn a_failure_or_an_open_reported_while_backing_off_changes_nothing() {
    let mut session = with_live_run();
    session.fail(dropped());
    let before = session.state.clone();

    for report in [Report::Failed(upgrade(None)), Report::Opened] {
        session.report(report);

        assert_eq!(session.out, []);
        assert_eq!(session.state, before);
    }
}

#[test]
fn the_old_socket_is_closed_after_its_timers_are_cancelled_and_before_the_wait_begins() {
    let mut session = with_live_run();
    session.report(Report::Reading);

    session.fail(dropped());

    let kinds: Vec<&str> = session
        .out
        .iter()
        .map(|output| match output {
            Output::CancelTimer(_) => "cancel",
            Output::CloseSocket => "close",
            Output::Deliver { .. } => "deliver",
            Output::StartTimer { .. } => "start",
            _ => "other",
        })
        .collect();
    assert_eq!(kinds, ["cancel", "close", "deliver", "start"]);
}

#[test]
fn a_live_source_refused_as_overloaded_past_the_give_up_limit_is_still_sent_again() {
    let mut session = with_live_run();
    let id = session.state.sources[0].id.clone();
    session.fail(dropped());
    session.advance(15 * 60).open();

    session.refuse(&id, "overloaded");

    assert_eq!(session.closed_runs(), []);
    assert!(session.delay(&TimerKind::Resend(id)).is_some());
}
