use super::session::{Session, dropped};
use crate::engine::io::Report;
use crate::engine::liveness::Liveness;
use crate::engine::settings::Settings;
use crate::engine::timers::TimerKind;
use std::time::Duration;

fn reading() -> Session {
    let mut session = Session::opened();
    session.report(Report::Reading);
    session
}

#[test]
fn reading_again_before_a_frame_does_not_start_the_clock_again() {
    let mut session = reading();
    let before = session.state.clone();

    session.advance(5).report(Report::Reading);

    assert_eq!(session.out, []);
    assert_eq!(session.state, before);
}

#[test]
fn the_window_is_a_setting() {
    let mut session = Session::with(Settings {
        liveness_window: Duration::from_secs(10),
        ..Settings::default()
    });
    session.ping();
    session.open();

    session.report(Report::Reading);

    assert_eq!(
        session.delay(&TimerKind::Liveness),
        Some(Duration::from_secs(5))
    );
}

#[test]
fn a_new_socket_starts_with_a_clean_clock() {
    let mut session = reading();
    session.advance(30).elapse(&TimerKind::Liveness);
    session.fail(dropped());

    session.open();

    assert_eq!(session.state.liveness, Liveness::default());
    assert_eq!(session.state.timers.armed(), []);
}

#[test]
fn reading_before_the_socket_is_open_is_ignored() {
    let mut session = Session::new();
    session.ping();
    let before = session.state.clone();

    session.report(Report::Reading);

    assert_eq!(session.out, []);
    assert_eq!(session.state, before);
}
