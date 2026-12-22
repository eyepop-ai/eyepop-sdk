"""Opens sockets, and decides what a failed one means for the Pipeline."""

from collections.abc import Iterable
from dataclasses import replace
from datetime import timedelta
from typing import assert_never

from eyepop._core import frames, timers, wire
from eyepop._core.backoff import FirstRetry, backoff
from eyepop._core.errors import ErrorInfo
from eyepop._core.listening import Listening
from eyepop._core.moment import Moment
from eyepop._core.outputs import (
    Accept,
    ClosedAsIdle,
    CloseSocket,
    CommandFailed,
    Connect,
    Deliver,
    GaveUp,
    GoIdle,
    IdleReason,
    Send,
    SocketHealth,
)
from eyepop._core.runs import end_run, end_stopped
from eyepop._core.sending import send_source
from eyepop._core.series import ReconnectSeries
from eyepop._core.state import Issuer, OpenSource, PendingCommand, Phase, SendState, State
from eyepop._core.supervision import (
    Circumstances,
    Failure,
    NewTokenReason,
    PopStopped,
    RestIdle,
    Retry,
    RetryWithNewToken,
    Terminal,
    classify,
)
from eyepop._core.transition import Transition
from eyepop._core.waiting import expire, send_head
from eyepop._core.waiting_list import WaitingList
from eyepop.protocol import ReconnectedMessage, ReconnectingMessage


def connect(t: Transition, moment: Moment) -> Transition:
    """The first connect of an idle Pipeline."""
    return request_socket(
        t.change(series=ReconnectSeries(reconnecting_since=moment.elapsed)), moment
    )


def request_socket(t: Transition, moment: Moment) -> Transition:
    state = t.state
    epoch = state.epoch + 1
    token = state.credential.token_use(moment.now, state.settings.token_margin)
    return t.change(phase=Phase.CONNECTING, epoch=epoch).emit(Connect(epoch, token))


def opened(t: Transition, moment: Moment) -> Transition:
    t = t.change(
        phase=Phase.OPEN,
        listening=Listening(),
        series=t.state.series.opened(moment.elapsed),
        waiting=t.state.waiting.reopened(),
    ).emit(Accept(t.state.epoch))
    t = _resend_sources(_resend_commands(t))
    # The time without a socket counts towards the wait bound.
    t = send_head(expire(t, moment))
    if t.state.series.after_failure:
        t = t.emit(*(Deliver(source.id, ReconnectedMessage()) for source in t.state.sources))
    return t.change(series=t.state.series.recovered())


def fail(t: Transition, failure: Failure, moment: Moment) -> Transition:
    state = t.state
    circumstances = Circumstances(
        pop_pending=state.pending_set_pop() is not None,
        upgrade_retried=state.series.upgrade_retried,
        has_work=bool(state.sources or state.pending),
    )
    verdict = classify(failure, circumstances)
    match verdict:
        case RestIdle():
            return go_idle(t, SocketHealth.FAILED, ClosedAsIdle())
        case Terminal(cause):
            return _give_up(t, cause, SocketHealth.FAILED)
        case PopStopped(cause):
            return _pop_stopped(t, cause, moment)
        case Retry(cause, floor):
            return _reconnect(t, cause, moment, floor=floor)
        case RetryWithNewToken(cause, reason):
            return _reconnect_with_new_token(t, cause, reason, moment)
        case _:
            assert_never(verdict)


def pop_refused(state: State, cause: ErrorInfo) -> State:
    """With no pop ever applied there is nothing to fall back on, so other commands fail too."""
    return replace(state, pop_error=cause) if state.pop is None else state


def stop_for_pop(t: Transition, cause: ErrorInfo, socket: SocketHealth) -> Transition:
    """The pop a reconnect sent failed, and sending it again would fail the same way."""
    return _give_up(t.change(pop=None, pop_error=cause), cause, socket)


def go_idle(t: Transition, socket: SocketHealth, reason: IdleReason) -> Transition:
    return (
        t.cancel_timers()
        .change(
            phase=Phase.IDLE,
            sources=(),
            waiting=WaitingList(),
            pending=(),
            uploads=t.state.uploads.cleared(),
        )
        .emit(GoIdle(socket, reason))
    )


def fail_pending(t: Transition, cause: ErrorInfo) -> Transition:
    waited_for = (p for p in t.state.pending if p.issuer is Issuer.CALLER)
    return t.emit(*(CommandFailed(pending.id, cause) for pending in waited_for))


def _resend_commands(t: Transition) -> Transition:
    pending = tuple(p for p in t.state.pending if p.issuer is Issuer.CALLER)
    pop = t.state.pop
    if pop is not None:
        command_id, t = t.new_id()
        restored = PendingCommand(wire.SetPop(command_id, pop), Issuer.RECONNECT)
        pending = (restored, *pending)
    return t.change(pending=pending).emit(*(Send(frames.encode(p.command)) for p in pending))


def _resend_sources(t: Transition) -> Transition:
    for source in t.state.sources:
        if source.is_stopping:
            t = end_stopped(t, source)
        elif source.id not in t.state.waiting:
            t = send_source(t, source, SendState.SENT_AGAIN)
    return t


def _pop_stopped(t: Transition, cause: ErrorInfo, moment: Moment) -> Transition:
    pending = t.state.pending_set_pop()
    if pending is not None:
        if pending.issuer is Issuer.RECONNECT:
            return stop_for_pop(t, cause, SocketHealth.FAILED)
        t = t.emit(CommandFailed(pending.id, cause))
        t = t.to(pop_refused(t.state.without_pending(pending.id), cause))
    return _reconnect(t, cause, moment)


def _reconnect_with_new_token(
    t: Transition, cause: ErrorInfo, reason: NewTokenReason, moment: Moment
) -> Transition:
    series = t.state.series
    if reason is NewTokenReason.UPGRADE_REFUSED:
        series = series.with_upgrade_retried()
    owing = t.change(series=series, credential=t.state.credential.owing_exchange())
    return _reconnect(owing, cause, moment, first_retry=FirstRetry.AT_ONCE)


def _reconnect(
    t: Transition,
    cause: ErrorInfo,
    moment: Moment,
    *,
    floor: timedelta | None = None,
    first_retry: FirstRetry = FirstRetry.WAITS,
) -> Transition:
    state = t.state
    attempt, since = state.attempt(moment.elapsed), state.series_start(moment.elapsed)
    delay = backoff(attempt, moment.random, state.settings, floor=floor, first_retry=first_retry)
    gave_up = moment.elapsed - since >= state.settings.give_up_duration
    if gave_up and not any(source.is_live for source in state.sources):
        return _give_up(t, cause, SocketHealth.FAILED)

    t = (
        t.to(state.without_resends())
        .cancel_timers()
        .change(
            series=state.series.failed(attempt, since),
            uploads=state.uploads.cleared(),
            waiting=state.waiting.without_probe(),
            diagnostics=state.diagnostics.reconnecting(cause),
        )
        .emit(CloseSocket())
    )
    if gave_up:
        t = _keep_live_sources(t, cause)
    notice = ReconnectingMessage(cause.to_cause(), attempt + 1, delay // timedelta(milliseconds=1))
    t = t.emit(*(Deliver(source.id, notice) for source in t.state.sources))
    if delay > timedelta(0):
        return t.change(phase=Phase.BACKING_OFF).arm(timers.Backoff(), delay)
    return request_socket(t, moment)


def _keep_live_sources(t: Transition, cause: ErrorInfo) -> Transition:
    live = tuple(source for source in t.state.sources if source.is_live)
    finite = (source for source in t.state.sources if not source.is_live)
    kept = t.state.waiting.keeping({source.id for source in live})
    return _end_runs(t, finite, cause).change(sources=live, waiting=kept)


def _give_up(t: Transition, cause: ErrorInfo, socket: SocketHealth) -> Transition:
    ended = fail_pending(_end_runs(t, t.state.sources, cause), cause)
    recorded = ended.change(diagnostics=t.state.diagnostics.failed(cause))
    return go_idle(recorded, socket, GaveUp(cause))


def _end_runs(t: Transition, sources: Iterable[OpenSource], cause: ErrorInfo) -> Transition:
    for source in sources:
        t = end_run(t, source, cause)
    return t
