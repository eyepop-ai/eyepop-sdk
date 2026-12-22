"""A source refused with queue_full waits here. Only the head is sent, when a slot may be free."""

from dataclasses import replace

from eyepop._core import timers
from eyepop._core.backoff import backoff
from eyepop._core.errors import ErrorInfo, ErrorKind
from eyepop._core.moment import Moment
from eyepop._core.outputs import CloseRun, Deliver
from eyepop._core.resending import restart_healthy
from eyepop._core.runs import close_run, end_stopped, forget
from eyepop._core.sending import send_source
from eyepop._core.state import OpenSource, Phase, SendState, State
from eyepop._core.transition import Transition
from eyepop._core.waiting_list import Arrival
from eyepop.protocol import EndMessage, QueuedMessage

LIST_FULL = ErrorInfo(
    ErrorKind.COMMAND_REJECTED, "the waiting list is full", error_code="queue_full"
)
_WAITED_TOO_LONG = ErrorInfo(
    ErrorKind.COMMAND_REJECTED, "the source waited too long for room", error_code="queue_full"
)


def join(t: Transition, source_id: str, arrival: Arrival, moment: Moment) -> Transition:
    position = t.state.waiting.place_for(arrival) + 1
    waiting = t.state.waiting.joined(source_id, arrival, moment.elapsed)
    queued = Deliver(source_id, QueuedMessage(position, len(waiting)))
    return t.change(waiting=waiting).emit(queued)


def refused(t: Transition, source: OpenSource, moment: Moment) -> Transition:
    """The server had no room for the source."""
    waiting = t.state.waiting
    if source.id in waiting:
        # A waiting source is on the wire only as the probe: any other refusal is a repeated one.
        if waiting.probe != source.id:
            return t
        return _arm(_taken_back(t.change(waiting=waiting.without_probe()), source), moment)
    # The server held an accepted source before, so the limit for newcomers does not apply to it.
    if not source.accepted and len(waiting) >= t.state.settings.waiting_limit:
        return forget(close_run(t, source, LIST_FULL), source.id)
    arrival = Arrival.RETURNED if source.accepted else Arrival.NEWCOMER
    return _arm(join(_taken_back(t, source), source.id, arrival, moment), moment)


def taken(t: Transition, source_id: str, moment: Moment) -> Transition:
    """The server answered for the source, so it holds it. For the head this is progress."""
    source = t.state.sent_source(source_id)
    if source is None:
        return t
    if not source.accepted or source.send is SendState.SENT_AGAIN:
        accepted = replace(source, send=SendState.SENT, accepted=True)
        t = t.to(t.state.with_source(accepted))
    if t.state.waiting.probe != source_id:
        return t
    waiting = t.state.waiting.head_taken(source_id, moment.elapsed)
    return send_head(t.change(waiting=waiting))


def send_head(t: Transition) -> Transition:
    """Sends the head, unless one is out or a source sent again is unanswered: its refusal would
    put it ahead."""
    state = t.state
    if (
        not state.waiting
        or state.waiting.probe is not None
        or any(source.send is SendState.SENT_AGAIN for source in state.sources)
    ):
        return t
    head = state.waiting_sources()[0]
    # Cancelled while it was out, and the socket dropped before the answer.
    if head.is_stopping:
        return send_head(end_stopped(t, head))
    probing = t.change(waiting=state.waiting.probing(head.id)).cancel(timers.Waiting())
    return send_source(probing, head, SendState.SENT)


def expire(t: Transition, moment: Moment) -> Transition:
    """Ends the finite sources that waited too long. The head that is out has an answer coming."""
    bound = t.state.settings.wait_bound
    for waiter, source in zip(t.state.waiting.waiters, t.state.waiting_sources(), strict=True):
        is_out = waiter.source_id == t.state.waiting.probe
        if not is_out and not source.is_live and moment.elapsed - waiter.since >= bound:
            t = forget(close_run(t, source, _WAITED_TOO_LONG), source.id)
    return t


def preempt(t: Transition, moment: Moment) -> Transition:
    """The server drops its queue for a preempting source, so what waits for room in it ends too."""
    for source in t.state.waiting_sources():
        if source.is_stopping:
            t = end_stopped(t, source)
        else:
            t = restart_healthy(t, source, moment)
            t = t.emit(Deliver(source.id, EndMessage(source.id, "preempted")))
            t = forget(close_run(t, source, None), source.id)
    return t


def settle(before: State, t: Transition, moment: Moment) -> Transition:
    """Runs after every step, so no handler can strand the list. With the socket open and sources
    waiting, the head is out, a source sent again awaits its answer, or the timer is armed."""
    if t.state.phase is not Phase.OPEN or not t.state.waiting:
        return t
    t = expire(t, moment)
    if _freed_a_slot(before, t) or not t.state.timers.is_armed(timers.Waiting()):
        return send_head(t)
    return t


def _freed_a_slot(before: State, t: Transition) -> bool:
    closed = {output.run_id for output in t.outputs if isinstance(output, CloseRun)}
    return any(
        source.accepted and source.id in closed and source.id not in before.waiting
        for source in before.sources
    )


def _taken_back(t: Transition, source: OpenSource) -> Transition:
    unsent = t.state.with_source(replace(source, send=SendState.SENT))
    return t.to(unsent).remove_uploads(source.id)


def _arm(t: Transition, moment: Moment) -> Transition:
    if t.state.waiting.probe is not None or t.state.timers.is_armed(timers.Waiting()):
        return t
    t = expire(t, moment)
    state = t.state
    if not state.waiting:
        return t
    delay = backoff(state.waiting.attempt, moment.random, state.settings)
    for waiter, source in zip(state.waiting.waiters, state.waiting_sources(), strict=True):
        if not source.is_live:
            # Not a sum with the bound, which may be the longest timedelta there is.
            delay = min(delay, state.settings.wait_bound - (moment.elapsed - waiter.since))
    return t.change(waiting=state.waiting.attempt_counted()).arm(timers.Waiting(), delay)
