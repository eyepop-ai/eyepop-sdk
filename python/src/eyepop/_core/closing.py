"""The caller's close, which nothing outlives."""

from typing import assert_never

from eyepop._core import frames, inputs, wire
from eyepop._core.connection import fail_pending, go_idle
from eyepop._core.errors import ErrorInfo, ErrorKind
from eyepop._core.outputs import (
    ClosedByCaller,
    CloseRun,
    CommandFailed,
    Errored,
    Issued,
    Send,
    SocketHealth,
)
from eyepop._core.runs import close_run
from eyepop._core.state import Phase
from eyepop._core.transition import Transition

_CLOSED = ErrorInfo(ErrorKind.CLOSED, "the pipeline was closed")


def close(t: Transition) -> Transition:
    if t.state.phase is Phase.OPEN:
        command_id, t = t.new_id()
        t = t.emit(Send(frames.encode(wire.Quit(command_id))))
    for source in t.state.sources:
        t = close_run(t, source, None)
    t = go_idle(fail_pending(t, _CLOSED), SocketHealth.USABLE, ClosedByCaller())
    return t.change(phase=Phase.CLOSED)


def refuse(t: Transition, incoming: inputs.Input) -> Transition:
    """Answers an input that arrives after the close."""
    match incoming:
        case inputs.SetPop() | inputs.GetGraph() | inputs.Ping():
            command_id, t = t.new_id()
            return t.emit(Issued(command_id), CommandFailed(command_id, _CLOSED))
        case inputs.SetSource():
            run_id, t = t.new_id()
            return t.emit(Issued(run_id), CloseRun(run_id, Errored(_CLOSED)))
        case (
            inputs.StopSource()
            | inputs.Quit()
            | inputs.Elapsed()
            | inputs.Opened()
            | inputs.Exchanged()
            | inputs.Failed()
            | inputs.Reading()
            | inputs.Received()
            | inputs.Malformed()
            | inputs.UploadRead()
            | inputs.UploadFailed()
        ):
            return t
        case _:
            assert_never(incoming)
