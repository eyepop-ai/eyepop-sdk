"""Sends a source again on the same socket, after a delay."""

from dataclasses import replace
from datetime import timedelta
from typing import Literal

from eyepop._core import timers
from eyepop._core.backoff import backoff
from eyepop._core.moment import Moment
from eyepop._core.outputs import Deliver
from eyepop._core.sending import send_source
from eyepop._core.state import OpenSource, SendState
from eyepop._core.transition import Transition
from eyepop.protocol import RetryingMessage


def schedule_resend(
    t: Transition,
    source: OpenSource,
    moment: Moment,
    *,
    reason: Literal["eos", "error", "overloaded"],
    error_code: str | None = None,
    text: str | None,
) -> Transition:
    state = t.state
    attempt = state.attempt(moment.elapsed)
    delay = backoff(attempt, moment.random, state.settings)
    series = state.series.resend_scheduled(attempt, state.series_start(moment.elapsed))
    awaiting = state.with_source(replace(source, send=SendState.AWAITING_RESEND))
    notice = RetryingMessage(
        reason, attempt + 1, delay // timedelta(milliseconds=1), error_code, text
    )
    t = t.to(awaiting).change(series=series).emit(Deliver(source.id, notice))
    return t.arm(timers.Resend(source.id), delay).remove_uploads(source.id)


def restart_healthy(t: Transition, ending: OpenSource, moment: Moment) -> Transition:
    """The wait for a resend stopped the healthy clock, and no resend will start it again."""
    if ending.send is not SendState.AWAITING_RESEND:
        return t
    return t.change(series=t.state.series.healthy_from(moment.elapsed))


def resend(t: Transition, source_id: str, moment: Moment) -> Transition:
    source = t.state.source(source_id)
    if source is None or source.send is not SendState.AWAITING_RESEND:
        return t
    # A waiting source goes as the probe. Marked as sent again, it would wait for its own answer.
    send = SendState.SENT if source_id in t.state.waiting else SendState.SENT_AGAIN
    return send_source(t.change(series=t.state.series.healthy_from(moment.elapsed)), source, send)
