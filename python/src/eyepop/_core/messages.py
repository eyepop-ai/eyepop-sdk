"""What a message of the server means."""

from typing import assert_never

from eyepop._core import wire
from eyepop._core.connection import pop_refused, stop_for_pop
from eyepop._core.errors import ErrorInfo, ErrorKind
from eyepop._core.moment import Moment
from eyepop._core.outputs import CommandFailed, Completed, Deliver, SocketHealth
from eyepop._core.resending import schedule_resend
from eyepop._core.runs import close_run, end_stopped, forget
from eyepop._core.source import Mode
from eyepop._core.state import Issuer, OpenSource, PendingCommand
from eyepop._core.transition import Transition
from eyepop._core.waiting import refused, taken
from eyepop.protocol import (
    DroppedMessage,
    EndMessage,
    PredictionMessage,
    StartMessage,
    UsageMessage,
)


def receive(t: Transition, message: wire.Message, moment: Moment) -> Transition:
    match message:
        case wire.Result() | wire.Pong():
            return _answered(t, message, moment)
        case wire.Send(id=source_id, credit=credit, member=member):
            return _granted(t, source_id, member, credit)
        case wire.Credit(id=source_id, bytes=credit, member=member):
            return _granted(t, source_id, member, credit)
        case StartMessage() | PredictionMessage() | DroppedMessage() | UsageMessage():
            if t.state.sent_source(message.id) is None:
                return t
            return taken(t.emit(Deliver(message.id, message)), message.id, moment)
        case EndMessage():
            return _ended(t, message, moment)
        case wire.ErrorMessage():
            return _refused(t, message, moment)
        case wire.Done() | wire.UnknownMessage():
            return t
        case _:
            assert_never(message)


def _answered(t: Transition, answer: wire.Result | wire.Pong, moment: Moment) -> Transition:
    pending = t.state.pending_command(answer.id)
    if pending is None:
        return taken(t, answer.id, moment)
    t = t.to(t.state.without_pending(pending.id))
    if isinstance(pending.command, wire.SetPop):
        t = t.change(pop=pending.command.pop, pop_error=None)
    if pending.issuer is Issuer.RECONNECT:
        return t
    return t.emit(Completed(pending.id, answer))


def _granted(t: Transition, source_id: str, member: int | None, credit: int) -> Transition:
    uploads, reads = t.state.uploads.grant(t.state.epoch, source_id, member, credit)
    return t.change(uploads=uploads).emit(*reads)


def _ended(t: Transition, end: EndMessage, moment: Moment) -> Transition:
    source = t.state.sent_source(end.id)
    # The server does not hold a source the list holds back, so this ends no Run.
    if source is None or t.state.waiting.holds_back(end.id):
        return t
    if source.is_stopping:
        return end_stopped(t, source)
    # A live source that ends this way is a stream that stopped, not a result.
    if source.is_live and (end.reason == "eos" or end.reason == "error"):
        return schedule_resend(t, source, moment, reason=end.reason, text=end.message)
    return forget(close_run(t.emit(Deliver(end.id, end)), source, None), end.id)


def _refused(t: Transition, error: wire.ErrorMessage, moment: Moment) -> Transition:
    rejected = ErrorInfo(
        ErrorKind.COMMAND_REJECTED,
        f"the server refused the command: {error.message}",
        error_code=error.error,
    )
    if pending := t.state.pending_command(error.id):
        return _command_refused(t, pending, rejected)
    if error.id is not None and (source := t.state.sent_source(error.id)):
        return _source_refused(t, source, rejected, error.message, moment)
    return t.change(diagnostics=t.state.diagnostics.failed(rejected))


def _command_refused(t: Transition, pending: PendingCommand, cause: ErrorInfo) -> Transition:
    t = t.to(t.state.without_pending(pending.id))
    if pending.issuer is Issuer.RECONNECT:
        return stop_for_pop(t, cause, SocketHealth.USABLE)
    if isinstance(pending.command, wire.SetPop):
        t = t.to(pop_refused(t.state, cause))
    return t.emit(CommandFailed(pending.id, cause))


def _source_refused(
    t: Transition, source: OpenSource, cause: ErrorInfo, text: str, moment: Moment
) -> Transition:
    if source.is_stopping:
        return end_stopped(t, source)
    match cause.error_code:
        case "queue_full" if source.source.options.mode is not Mode.PREEMPT:
            return refused(t, source, moment)
        case "overloaded":
            return _overloaded(t, source, cause, text, moment)
        case _:
            return forget(close_run(t, source, cause), source.id)


def _overloaded(
    t: Transition, source: OpenSource, cause: ErrorInfo, text: str, moment: Moment
) -> Transition:
    # A waiting source is on the wire only as the probe, so this answers no send of it.
    if t.state.waiting.holds_back(source.id):
        return t
    failing_for = moment.elapsed - t.state.series_start(moment.elapsed)
    if not source.is_live and failing_for >= t.state.settings.give_up_duration:
        return forget(close_run(t, source, cause), source.id)
    return schedule_resend(
        t, source, moment, reason="overloaded", error_code=cause.error_code, text=text
    )
