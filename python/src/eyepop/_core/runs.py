"""How a Run ends."""

from typing import assert_never

from eyepop._core import timers
from eyepop._core.errors import ErrorInfo
from eyepop._core.outputs import CloseRun, Deliver, Errored, Finished, Outcome, StreamBroke
from eyepop._core.state import Cancelled, OpenSource, StreamFailed
from eyepop._core.transition import Transition
from eyepop.protocol import EndMessage


def close_run(t: Transition, source: OpenSource, cause: ErrorInfo | None) -> Transition:
    return t.emit(CloseRun(source.id, _outcome(source, cause)))


def end_run(t: Transition, source: OpenSource, cause: ErrorInfo | None) -> Transition:
    """Closes the Run, after an end for a source that was stopping: the server's never comes."""
    if source.is_stopping:
        t = t.emit(Deliver(source.id, EndMessage(source.id, "stopped")))
    return close_run(t, source, cause)


def end_stopped(t: Transition, source: OpenSource) -> Transition:
    return forget(end_run(t, source, None), source.id)


def forget(t: Transition, source_id: str) -> Transition:
    t = t.to(t.state.without_source(source_id)).cancel(timers.Resend(source_id))
    if not t.state.waiting:
        t = t.change(waiting=t.state.waiting.attempts_reset()).cancel(timers.Waiting())
    return t.remove_uploads(source_id)


# The one place an outcome is decided: a cancel wins, then the caller's stream, then the cause.
def _outcome(source: OpenSource, cause: ErrorInfo | None) -> Outcome:
    match source.stop:
        case Cancelled():
            return Finished()
        case StreamFailed(failure):
            return StreamBroke(failure)
        case None:
            return Finished() if cause is None else Errored(cause)
        case _:
            assert_never(source.stop)
