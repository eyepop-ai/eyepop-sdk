"""Notices a silent socket. One lazy timer looks again when it runs out, so a frame costs none."""

from eyepop._core import frames, timers, wire
from eyepop._core.connection import fail
from eyepop._core.listening import Listening
from eyepop._core.moment import Moment
from eyepop._core.outputs import Send
from eyepop._core.supervision import SocketSilent
from eyepop._core.transition import Transition

_PING = wire.Ping("liveness")


def listen(t: Transition, moment: Moment) -> Transition:
    state = t.state
    if state.listening.since is not None:
        return t
    t = t.change(listening=Listening(since=moment.elapsed))
    if state.timers.is_armed(timers.Liveness()):
        return t
    return t.arm(timers.Liveness(), state.settings.liveness / 2)


def heard(t: Transition) -> Transition:
    return t.change(listening=Listening())


def look(t: Transition, moment: Moment) -> Transition:
    since, window = t.state.listening.since, t.state.settings.liveness
    if since is None:
        return t
    quiet = moment.elapsed - since
    if quiet >= window:
        return fail(t, SocketSilent(), moment)
    # The transport answers the server's own pings, so only a ping of ours tests the pipeline.
    if quiet >= window / 2 and not t.state.listening.pinged:
        t = t.change(listening=t.state.listening.with_ping_sent())
        t = t.emit(Send(frames.encode(_PING)))
    limit = window if t.state.listening.pinged else window / 2
    return t.arm(timers.Liveness(), limit - quiet)
