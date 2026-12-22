from dataclasses import dataclass, replace
from datetime import timedelta

from eyepop._core.outputs import CancelTimer, StartTimer


@dataclass(frozen=True, slots=True)
class Backoff:
    """The wait before a reconnect."""


@dataclass(frozen=True, slots=True)
class Liveness:
    pass


@dataclass(frozen=True, slots=True)
class Waiting:
    """The wait before the head of the waiting list is sent again."""


@dataclass(frozen=True, slots=True)
class Resend:
    source_id: str


TimerKind = Backoff | Liveness | Waiting | Resend


@dataclass(frozen=True, slots=True)
class ArmedTimer:
    id: int
    kind: TimerKind


@dataclass(frozen=True, slots=True)
class TimerTable:
    """The timers the shell runs. One that runs out and is not here is stale."""

    armed: tuple[ArmedTimer, ...] = ()
    next_id: int = 1

    def is_armed(self, kind: TimerKind) -> bool:
        return any(timer.kind == kind for timer in self.armed)

    def arm(self, kind: TimerKind, delay: timedelta) -> tuple["TimerTable", StartTimer]:
        timer = ArmedTimer(self.next_id, kind)
        return TimerTable((*self.armed, timer), self.next_id + 1), StartTimer(timer.id, delay)

    def cancel(self, kind: TimerKind) -> tuple["TimerTable", tuple[CancelTimer, ...]]:
        kept = tuple(timer for timer in self.armed if timer.kind != kind)
        cancelled = tuple(CancelTimer(timer.id) for timer in self.armed if timer.kind == kind)
        return replace(self, armed=kept), cancelled

    def cancel_all(self) -> tuple["TimerTable", tuple[CancelTimer, ...]]:
        return replace(self, armed=()), tuple(CancelTimer(timer.id) for timer in self.armed)

    def elapse(self, timer_id: int) -> tuple["TimerTable", TimerKind] | None:
        for elapsed in self.armed:
            if elapsed.id == timer_id:
                kept = tuple(timer for timer in self.armed if timer is not elapsed)
                return replace(self, armed=kept), elapsed.kind
        return None
