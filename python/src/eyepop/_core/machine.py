from dataclasses import replace
from typing import assert_never

from eyepop._core import closing, commands, connection, inputs, liveness, sources, timers, waiting
from eyepop._core.credential import Credential
from eyepop._core.messages import receive
from eyepop._core.moment import Moment
from eyepop._core.outputs import Output
from eyepop._core.resending import resend
from eyepop._core.state import Phase, State
from eyepop._core.transition import Transition


def step(state: State, incoming: inputs.Input, moment: Moment) -> tuple[State, tuple[Output, ...]]:
    """The Pipeline's next state and what the shell must do, in order."""
    if isinstance(incoming, inputs.Bound) and incoming.epoch != state.epoch:
        return state, ()
    if state.phase is Phase.CLOSED:
        done = closing.refuse(Transition(state), incoming)
    else:
        done = waiting.settle(state, _take(Transition(state), incoming, moment), moment)
    diagnostics = done.state.diagnostics.reported(done.outputs)
    return replace(done.state, diagnostics=diagnostics), done.outputs


def _take(t: Transition, incoming: inputs.Input, moment: Moment) -> Transition:
    phase = t.state.phase
    match incoming:
        case inputs.SetPop(pop):
            return commands.set_pop(t, pop, moment)
        case inputs.GetGraph(format, verbose):
            return commands.get_graph(t, format, verbose, moment)
        case inputs.Ping():
            return commands.ping(t, moment)
        case inputs.SetSource(source):
            return sources.open_source(t, source, moment)
        case inputs.StopSource(source_id):
            return sources.cancel(t, source_id, moment)
        case inputs.Quit():
            return closing.close(t)
        case inputs.Elapsed(timer_id):
            return _elapse(t, timer_id, moment)
        case inputs.Failed(failure=failure):
            is_failable = phase in (Phase.CONNECTING, Phase.OPEN)
            return connection.fail(t, failure, moment) if is_failable else t
        case inputs.Opened() | inputs.Exchanged():
            return _take_from_connect(t, incoming, moment) if phase is Phase.CONNECTING else t
        case _:
            return _take_from_socket(t, incoming, moment) if phase is Phase.OPEN else t


def _take_from_connect(t: Transition, incoming: inputs.FromConnect, moment: Moment) -> Transition:
    match incoming:
        case inputs.Exchanged(expires_at=expires_at):
            return t.change(credential=Credential(expires_at))
        case inputs.Opened():
            return connection.opened(t, moment)
        case _:
            assert_never(incoming)


def _take_from_socket(t: Transition, incoming: inputs.FromSocket, moment: Moment) -> Transition:
    match incoming:
        case inputs.Reading():
            return liveness.listen(t, moment)
        case inputs.Received(message=message):
            return receive(liveness.heard(t), message, moment)
        case inputs.Malformed(reason=reason):
            skipped = t.state.diagnostics.frame_skipped(reason)
            return liveness.heard(t).change(diagnostics=skipped)
        case inputs.UploadRead(epoch, source_id, token, data, last):
            uploads, sent = t.state.uploads.answer(epoch, source_id, token, data, last)
            return t.change(uploads=uploads).emit(*sent)
        case inputs.UploadFailed():
            return sources.stream_failed(t, incoming, moment)
        case _:
            assert_never(incoming)


# Leaving a phase cancels its timers, so one that is still armed fits the phase.
def _elapse(t: Transition, timer_id: int, moment: Moment) -> Transition:
    elapsed = t.state.timers.elapse(timer_id)
    if elapsed is None:
        return t
    table, kind = elapsed
    t = t.change(timers=table)
    match kind:
        case timers.Backoff():
            return connection.request_socket(t, moment)
        case timers.Liveness():
            return liveness.look(t, moment)
        case timers.Waiting():
            return waiting.send_head(waiting.expire(t, moment))
        case timers.Resend(source_id):
            return resend(t, source_id, moment)
        case _:
            assert_never(kind)
