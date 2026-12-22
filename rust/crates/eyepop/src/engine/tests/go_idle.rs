use super::session::{Session, closed, dropped, exchange, live, only, upgrade, url};
use crate::engine::error::ErrorKind;
use crate::engine::io::{IdleReason, Input, Output, SocketFate};

fn went_idle(session: &Session) -> (IdleReason, SocketFate) {
    let idle = session.out.iter().filter_map(|output| match output {
        Output::GoIdle { reason, socket } => Some((reason.clone(), *socket)),
        _ => None,
    });
    only(idle)
}

fn gave_up(session: &Session) -> (ErrorKind, SocketFate) {
    match went_idle(session) {
        (IdleReason::GaveUp(cause), socket) => (cause.kind, socket),
        other => panic!("did not give up: {other:?}"),
    }
}

#[test]
fn a_quit_goes_idle_because_the_caller_closed_the_pipeline() {
    let mut session = Session::opened();

    session.feed(Input::Quit);

    assert_eq!(
        went_idle(&session),
        (IdleReason::ClosedByCaller, SocketFate::ToBeClosed)
    );
}

#[test]
fn a_close_1000_idle_goes_idle_because_the_server_closed_an_idle_socket() {
    let mut session = Session::opened();

    session.fail(closed(1000, Some("idle")));

    assert_eq!(
        went_idle(&session),
        (IdleReason::IdleSocketClosed, SocketFate::AlreadyFailed)
    );
}

#[test]
fn a_terminal_failure_goes_idle_because_the_pipeline_gave_up_with_that_cause() {
    let mut session = Session::opened();
    session.set_source(live(url()));

    session.fail(closed(1009, Some("message_too_big")));

    assert_eq!(
        gave_up(&session),
        (ErrorKind::Closed, SocketFate::AlreadyFailed)
    );
}

#[test]
fn the_give_up_limit_goes_idle_with_the_cause_of_the_last_attempt() {
    let mut session = Session::opened();
    session.set_source(url());
    session.fail(dropped());

    session.advance(15 * 60).fail(upgrade(503));

    assert_eq!(
        gave_up(&session),
        (ErrorKind::UpgradeRefused, SocketFate::AlreadyFailed)
    );
}

#[test]
fn a_refused_set_pop_of_a_reconnect_goes_idle_with_the_refusal_and_a_socket_that_still_works() {
    let mut session = Session::opened();
    session.fail(dropped());
    session.open();
    let id = session.state.pending[0].id.clone();

    session.refuse(&id, "pop_invalid");

    assert_eq!(
        gave_up(&session),
        (ErrorKind::CommandRejected, SocketFate::ToBeClosed)
    );
}

#[test]
fn a_refused_exchange_with_nothing_open_gives_up_too() {
    let mut session = Session::new();
    session.set_pop();

    session.fail(exchange(401));

    assert_eq!(
        gave_up(&session),
        (ErrorKind::ExchangeFailed, SocketFate::AlreadyFailed)
    );
}
