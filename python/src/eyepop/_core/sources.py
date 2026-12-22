"""Opens a source, and stops one the caller cancelled or whose stream failed."""

from dataclasses import replace
from typing import assert_never

from eyepop._core import frames, wire
from eyepop._core.connection import connect
from eyepop._core.errors import ErrorInfo
from eyepop._core.given import owned
from eyepop._core.inputs import UploadFailed
from eyepop._core.moment import Moment
from eyepop._core.outputs import CloseRun, Errored, Issued, Send
from eyepop._core.runs import end_stopped
from eyepop._core.sending import send_source
from eyepop._core.source import Mode, Source, SourceOptions, set_source_command
from eyepop._core.state import Cancelled, OpenSource, Phase, SendState, State, StreamFailed
from eyepop._core.transition import Transition
from eyepop._core.waiting import LIST_FULL, join, preempt
from eyepop._core.waiting_list import Arrival


def open_source(t: Transition, source: Source, moment: Moment) -> Transition:
    source = _owned(source)
    run_id, t = t.new_id()
    t = t.emit(Issued(run_id))
    if t.state.pop_error is not None:
        return _refuse(t, run_id, t.state.pop_error)
    if source.options.mode is Mode.PREEMPT:
        t = preempt(t)
    must_wait = bool(t.state.waiting)
    if must_wait and len(t.state.waiting) >= t.state.settings.waiting_limit:
        return _refuse(t, run_id, LIST_FULL)
    opening = OpenSource(run_id, source)
    t = t.change(sources=(*t.state.sources, opening))
    if must_wait:
        return join(t, run_id, Arrival.NEWCOMER, moment)
    match t.state.phase:
        case Phase.OPEN:
            return send_source(t, opening, SendState.SENT)
        case Phase.IDLE:
            return connect(t, moment)
        case Phase.CONNECTING | Phase.BACKING_OFF | Phase.CLOSED:
            return t
        case _:
            assert_never(t.state.phase)


def cancel(t: Transition, source_id: str, moment: Moment) -> Transition:
    source = t.state.source(source_id)
    if source is None or isinstance(source.stop, Cancelled):
        return t
    cancelled = replace(source, stop=Cancelled())
    t = t.to(t.state.with_source(cancelled))
    # Its stream failed, so it is stopping already: the cancel only changes how its Run ends.
    return t if source.is_stopping else _stop(t, cancelled, moment)


def stream_failed(t: Transition, failed: UploadFailed, moment: Moment) -> Transition:
    source = t.state.source(failed.source_id)
    # A read no upload waits for is of an earlier send or a cancelled source.
    if source is None or not t.state.uploads.awaits(failed.source_id, failed.token):
        return t
    broken = replace(source, stop=StreamFailed(failed.cause))
    return _stop(t.to(t.state.with_source(broken)), broken, moment)


def _owned(source: Source) -> Source:
    def with_options(options: SourceOptions) -> Source:
        return replace(source, options=options)

    # Not the media: a copy of the function that opens a stream could copy the stream.
    options = owned(source.options, lambda kept: set_source_command("", with_options(kept)))
    return with_options(options)


def _refuse(t: Transition, run_id: str, error: ErrorInfo) -> Transition:
    return t.emit(CloseRun(run_id, Errored(error)))


def _stop(t: Transition, source: OpenSource, moment: Moment) -> Transition:
    if _server_has(t.state, source):
        stop = Send(frames.encode(wire.StopSource(source.id)))
        return t.emit(stop).remove_uploads(source.id)
    # The wait for a resend stopped the healthy clock, and no resend will start it again.
    if source.send is SendState.AWAITING_RESEND:
        t = t.change(series=t.state.series.healthy_from(moment.elapsed))
    return end_stopped(t, source)


def _server_has(state: State, source: OpenSource) -> bool:
    is_held_back = source.id in state.waiting and state.waiting.probe != source.id
    return (
        state.phase is Phase.OPEN
        and source.send is not SendState.AWAITING_RESEND
        and not state.uploads.is_unsent(source.id)
        and not is_held_back
    )
