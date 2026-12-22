from dataclasses import dataclass, replace
from datetime import timedelta
from typing import Any

from eyepop._core.outputs import Output
from eyepop._core.state import State
from eyepop._core.timers import TimerKind


@dataclass(frozen=True, slots=True)
class Transition:
    """A step under way: the state so far and the outputs that led to it, in order."""

    state: State
    outputs: tuple[Output, ...] = ()

    def emit(self, *outputs: Output) -> "Transition":
        return Transition(self.state, (*self.outputs, *outputs))

    def to(self, state: State) -> "Transition":
        return Transition(state, self.outputs)

    def change(self, **fields: Any) -> "Transition":
        return self.to(replace(self.state, **fields))

    def new_id(self) -> tuple[str, "Transition"]:
        return str(self.state.next_id), self.change(next_id=self.state.next_id + 1)

    def arm(self, kind: TimerKind, delay: timedelta) -> "Transition":
        timers, started = self.state.timers.arm(kind, delay)
        return self.change(timers=timers).emit(started)

    def cancel(self, kind: TimerKind) -> "Transition":
        timers, cancelled = self.state.timers.cancel(kind)
        return self.change(timers=timers).emit(*cancelled)

    def cancel_timers(self) -> "Transition":
        timers, cancelled = self.state.timers.cancel_all()
        return self.change(timers=timers).emit(*cancelled)

    def remove_uploads(self, source_id: str) -> "Transition":
        uploads, reads = self.state.uploads.remove(self.state.epoch, source_id)
        return self.change(uploads=uploads).emit(*reads)
