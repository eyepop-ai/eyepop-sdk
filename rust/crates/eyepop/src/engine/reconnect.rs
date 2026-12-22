//! What a failure of the socket does, and what a new socket is sent.

use super::backoff::{self, FirstRetry};
use super::error::{Error, ErrorKind};
use super::io::{IdleReason, Output, SocketFate};
use super::reconnect_series::ReconnectSeries;
use super::room;
use super::run_ending::{close_run, end_run, end_source};
use super::run_messages;
use super::sending::{Send, start};
use super::state::{Origin, PendingCommand, Phase, SendState};
use super::step::Step;
use super::supervision::{Facts, Failure, TokenRefusal, Verdict, classify};
use super::timers::TimerKind;
use crate::protocol::{Command, Quit, SetPop};
use serde_json::Map;
use std::time::Duration;

pub(super) fn connect_from_idle(step: &mut Step) {
    step.state.series = ReconnectSeries::begin(step.now());
    connect(step);
}

pub(super) fn connect(step: &mut Step) {
    let state = &mut step.state;
    let token = state
        .credential
        .token_for_connect(step.moment.now, state.settings.token_margin);
    state.phase = Phase::Connecting;
    state.epoch = state.epoch.saturating_add(1);
    let epoch = state.epoch;
    step.emit(Output::Connect { epoch, token });
}

pub(super) fn opened(step: &mut Step) {
    let now = step.now();
    let state = &mut step.state;
    state.phase = Phase::Open;
    state.liveness.stop();
    state.series.opened(now);
    state.waiting.socket_opened();
    state
        .pending
        .retain(|pending| pending.origin == Origin::Caller);
    if let Some(pop) = state.pop.clone() {
        let id = state.new_id();
        let command = Command::SetPop(SetPop {
            id: id.clone(),
            pop,
            raw: Map::new(),
        });
        let origin = Origin::Reconnect;
        state.pending.insert(
            0,
            PendingCommand {
                id,
                command,
                origin,
            },
        );
    }

    let epoch = state.epoch;
    step.emit(Output::Accept { epoch });
    for pending in step.state.pending.clone() {
        step.send(&pending.command);
    }
    for source in step.state.sources.clone() {
        if source.is_stopping() {
            end_source(step, &source.id, None);
        } else if !step.state.waiting.contains(&source.id) {
            start(step, &source.id, Send::Again);
        }
    }
    // The wait bound counts the time spent reconnecting, like the give-up limit.
    room::end_expired(step);
    room::try_send_head(step);
    if std::mem::take(&mut step.state.series.after_failure) {
        for id in step.state.source_ids() {
            step.deliver(&id, run_messages::reconnected());
        }
    }
}

pub(super) fn failed(step: &mut Step, failure: Failure) {
    let state = &step.state;
    let facts = Facts {
        pop_pending: state.pending.iter().any(PendingCommand::sets_pop),
        upgrade_retried: state.series.upgrade_retried,
        has_work: !state.sources.is_empty() || !state.pending.is_empty(),
    };
    match classify(failure, facts) {
        Verdict::Idle => go_idle(
            step,
            IdleReason::IdleSocketClosed,
            SocketFate::AlreadyFailed,
        ),
        Verdict::Terminal(cause) => give_up(step, cause, SocketFate::AlreadyFailed),
        Verdict::PopStopped(cause) => pop_stopped(step, cause),
        Verdict::Retry { cause, floor } => reconnect(step, cause, floor, FirstRetry::AfterBackoff),
        Verdict::RetryWithNewToken { cause, refusal } => {
            step.state.credential.exchange_owed = true;
            if refusal == TokenRefusal::AtUpgrade {
                step.state.series.upgrade_retried = true;
            }
            reconnect(step, cause, None, FirstRetry::AtOnce);
        }
    }
}

fn pop_stopped(step: &mut Step, cause: Error) {
    let pending = &mut step.state.pending;
    if let Some(position) = pending.iter().position(PendingCommand::sets_pop) {
        let set_pop = pending.remove(position);
        if set_pop.origin == Origin::Reconnect {
            return held_pop_failed(step, cause, SocketFate::AlreadyFailed);
        }
        set_pop_failed(step, set_pop.id, cause.clone());
    }
    reconnect(step, cause, None, FirstRetry::AfterBackoff);
}

pub(super) fn set_pop_failed(step: &mut Step, command_id: String, error: Error) {
    // With no pop to fall back on, other commands fail until a setPop works.
    if step.state.pop.is_none() {
        step.state.pop_error = Some(error.clone());
    }
    step.fail_command(command_id, error);
}

/// The pop a reconnect sent failed, and sending it again would fail the same way.
pub(super) fn held_pop_failed(step: &mut Step, cause: Error, socket: SocketFate) {
    step.state.pop = None;
    step.state.pop_error = Some(cause.clone());
    give_up(step, cause, socket);
}

fn reconnect(step: &mut Step, cause: Error, floor: Option<Duration>, first: FirstRetry) {
    let attempt = step.attempt();
    let series_start = step.series_start();
    let gives_up = step.gives_up(series_start);
    let state = &mut step.state;
    state.series.failed(attempt, series_start);
    if gives_up && !state.sources.iter().any(|source| source.is_live()) {
        return give_up(step, cause, SocketFate::AlreadyFailed);
    }
    let delay =
        backoff::before_reconnect(attempt, step.moment.random, floor, first, &state.settings);
    state.phase = Phase::BackingOff;
    state.uploads.clear();
    state.waiting.probe = None;
    // The timer of a resend goes with the socket, so its source waits for the next socket like any other.
    for source in &mut state.sources {
        if source.send == SendState::AwaitingResend {
            source.send = SendState::Sent;
        }
    }
    state.diagnostics.reconnecting(cause.clone());
    step.cancel_all_timers();
    step.emit(Output::CloseSocket);
    if gives_up {
        end_finite_sources(step, &cause);
    }
    for id in step.state.source_ids() {
        let reconnecting = run_messages::reconnecting(&cause, attempt.saturating_add(1), delay);
        step.deliver(&id, reconnecting);
    }
    if delay.is_zero() {
        connect(step);
    } else {
        step.arm(TimerKind::Backoff, delay);
    }
}

fn end_finite_sources(step: &mut Step, cause: &Error) {
    for source in step.state.sources.clone() {
        if !source.is_live() {
            end_source(step, &source.id, Some(cause.clone()));
        }
    }
}

fn give_up(step: &mut Step, cause: Error, socket: SocketFate) {
    for source in std::mem::take(&mut step.state.sources) {
        end_run(step, &source, Some(cause.clone()));
    }
    fail_pending(step, &cause);
    step.state.diagnostics.failed(cause.clone());
    go_idle(step, IdleReason::GaveUp(cause), socket);
}

pub(super) fn close(step: &mut Step) {
    if step.state.phase == Phase::Open {
        let id = step.state.new_id();
        step.send(&Command::Quit(Quit {
            id,
            raw: Map::new(),
        }));
    }
    for source in std::mem::take(&mut step.state.sources) {
        close_run(step, &source, None);
    }
    fail_pending(step, &closed());
    go_idle(step, IdleReason::ClosedByCaller, SocketFate::ToBeClosed);
}

pub(super) fn closed() -> Error {
    Error::new(ErrorKind::Closed, "the pipeline was closed")
}

fn fail_pending(step: &mut Step, cause: &Error) {
    for pending in std::mem::take(&mut step.state.pending) {
        if pending.origin == Origin::Caller {
            step.fail_command(pending.id, cause.clone());
        }
    }
}

fn go_idle(step: &mut Step, reason: IdleReason, socket: SocketFate) {
    step.state.phase = match reason {
        IdleReason::ClosedByCaller => Phase::Closed,
        IdleReason::IdleSocketClosed | IdleReason::GaveUp(_) => Phase::Idle,
    };
    step.state.waiting = Default::default();
    step.state.uploads.clear();
    step.cancel_all_timers();
    step.emit(Output::GoIdle { reason, socket });
}
