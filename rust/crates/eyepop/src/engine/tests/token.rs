use super::session::{HOUR, Session, closed, dropped, exchange, live, only, upgrade, url};
use crate::engine::io::{Input, TokenUse};
use crate::engine::settings::Settings;
use crate::engine::timers::TimerKind;
use std::time::Duration;

/// A live source whose token had this many seconds left when its socket dropped, with no backoff.
fn token_after_drop(seconds_left: u64, settings: Settings) -> TokenUse {
    let mut session = Session::with(settings);
    session.random = 0.0;
    session.set_source(live(url()));
    session.exchanged(Duration::from_secs(100));
    session.open();
    session.advance(100 - seconds_left).fail(dropped());
    only(session.connects())
}

#[test]
fn a_token_with_less_than_a_minute_left_is_exchanged_again() {
    for (left, want) in [
        (61, TokenUse::Held),
        (60, TokenUse::Held),
        (59, TokenUse::Exchange),
        (0, TokenUse::Exchange),
    ] {
        assert_eq!(
            token_after_drop(left, Settings::default()),
            want,
            "{left} s left"
        );
    }
}

#[test]
fn the_margin_is_a_setting() {
    for (left, want) in [(10, TokenUse::Held), (9, TokenUse::Exchange)] {
        let settings = Settings {
            token_margin: Duration::from_secs(10),
            ..Settings::default()
        };
        assert_eq!(token_after_drop(left, settings), want, "{left} s left");
    }
}

#[test]
fn an_expired_token_is_exchanged_again() {
    let mut session = Session::opened();
    session.random = 0.0;

    session.advance(2 * 60 * 60).fail(dropped());

    assert_eq!(session.connects(), [TokenUse::Exchange]);
}

#[test]
fn the_margin_is_judged_when_the_backoff_ends_not_when_it_begins() {
    let mut session = Session::new();
    session.set_source(live(url()));
    session.exchanged(Duration::from_secs(100));
    session.open();
    session.fail(dropped());

    session.advance(41).elapse(&TimerKind::Backoff);

    assert_eq!(session.connects(), [TokenUse::Exchange]);
}

#[test]
fn a_token_that_arrives_after_quit_is_ignored() {
    let mut session = Session::new();
    session.ping();
    session.feed(Input::Quit);
    let before = session.state.clone();

    session.exchanged(HOUR);

    assert_eq!(session.state, before);
}

#[test]
fn a_forced_exchange_stays_owed_until_a_token_arrives() {
    let mut session = Session::opened();
    session.set_source(live(url()));
    session.fail(upgrade(401));
    session.fail(exchange(503));
    session.elapse(&TimerKind::Backoff);
    assert_eq!(session.connects(), [TokenUse::Exchange]);

    session.exchanged(HOUR);
    session.open();
    session.random = 0.0;
    session.fail(dropped());

    assert_eq!(session.connects(), [TokenUse::Held]);
}

#[test]
fn an_expired_credential_is_exchanged_however_long_the_token_had_left() {
    let mut session = Session::opened();
    session.set_source(live(url()));

    session.fail(closed(1008, Some("credential_expired")));

    assert_eq!(session.connects(), [TokenUse::Exchange]);
}
