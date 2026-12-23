use super::session::{Session, closed, exchange, only};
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
fn a_refused_exchange_with_nothing_open_gives_up_too() {
    let mut session = Session::new();
    session.set_pop();

    session.fail(exchange(401));

    assert_eq!(
        gave_up(&session),
        (ErrorKind::ExchangeFailed, SocketFate::AlreadyFailed)
    );
}
