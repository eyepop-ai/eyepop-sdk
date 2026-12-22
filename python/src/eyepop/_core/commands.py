"""The caller's commands, other than those about a source."""

from typing import Literal, assert_never

from eyepop._core import frames, wire
from eyepop._core.connection import connect
from eyepop._core.given import owned
from eyepop._core.moment import Moment
from eyepop._core.outputs import CommandFailed, Issued, Send
from eyepop._core.state import PendingCommand, Phase
from eyepop._core.transition import Transition


def set_pop(t: Transition, pop: wire.Pop, moment: Moment) -> Transition:
    pop = owned(pop, lambda kept: wire.SetPop("", kept))
    command_id, t = t.new_id()
    t = t.emit(Issued(command_id)).change(pop_error=None)
    return _give(t, wire.SetPop(command_id, pop), moment)


def get_graph(
    t: Transition, format: Literal["dot", "png", "pdf"], verbose: bool | None, moment: Moment
) -> Transition:
    command_id, t = t.new_id()
    return _give(t.emit(Issued(command_id)), wire.GetGraph(command_id, format, verbose), moment)


def ping(t: Transition, moment: Moment) -> Transition:
    command_id, t = t.new_id()
    return _give(t.emit(Issued(command_id)), wire.Ping(command_id), moment)


def _give(
    t: Transition, command: wire.SetPop | wire.GetGraph | wire.Ping, moment: Moment
) -> Transition:
    if t.state.pop_error is not None:
        return t.emit(CommandFailed(command.id, t.state.pop_error))
    t = t.change(pending=(*t.state.pending, PendingCommand(command)))
    match t.state.phase:
        case Phase.OPEN:
            return t.emit(Send(frames.encode(command)))
        case Phase.IDLE:
            return connect(t, moment)
        case Phase.CONNECTING | Phase.BACKING_OFF | Phase.CLOSED:
            return t
        case _:
            assert_never(t.state.phase)
