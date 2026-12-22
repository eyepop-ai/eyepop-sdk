from collections.abc import Container
from dataclasses import dataclass, replace
from datetime import timedelta
from enum import Enum, auto


class Arrival(Enum):
    NEWCOMER = auto()
    """Never held by the server, or held on an earlier socket."""
    RETURNED = auto()
    """Refused on this socket after the server had held it, so it stays ahead of the newcomers."""


@dataclass(frozen=True, slots=True)
class Waiter:
    source_id: str
    since: timedelta
    arrival: Arrival


@dataclass(frozen=True, slots=True)
class WaitingList:
    """The sources the server had no room for, first in, first out. Each is an open source too."""

    waiters: tuple[Waiter, ...] = ()
    probe: str | None = None
    """The head, while it is sent and not answered."""
    attempt: int = 0
    """Refusals of the head since one was last accepted."""

    def __len__(self) -> int:
        return len(self.waiters)

    def __contains__(self, source_id: str) -> bool:
        return any(waiter.source_id == source_id for waiter in self.waiters)

    def holds_back(self, source_id: str) -> bool:
        """Whether it waits its turn. Only the probe is on the wire."""
        return source_id in self and self.probe != source_id

    def place_for(self, arrival: Arrival) -> int:
        if arrival is Arrival.NEWCOMER:
            return len(self.waiters)
        return sum(waiter.arrival is Arrival.RETURNED for waiter in self.waiters)

    def joined(self, source_id: str, arrival: Arrival, now: timedelta) -> "WaitingList":
        place = self.place_for(arrival)
        waiter = Waiter(source_id, now, arrival)
        return replace(self, waiters=(*self.waiters[:place], waiter, *self.waiters[place:]))

    def without(self, source_id: str) -> "WaitingList":
        return replace(
            self,
            waiters=tuple(w for w in self.waiters if w.source_id != source_id),
            probe=None if self.probe == source_id else self.probe,
        )

    def keeping(self, source_ids: Container[str]) -> "WaitingList":
        return replace(self, waiters=tuple(w for w in self.waiters if w.source_id in source_ids))

    def probing(self, source_id: str) -> "WaitingList":
        return replace(self, probe=source_id)

    def without_probe(self) -> "WaitingList":
        return replace(self, probe=None)

    def attempt_counted(self) -> "WaitingList":
        return replace(self, attempt=self.attempt + 1)

    def attempts_reset(self) -> "WaitingList":
        return replace(self, attempt=0)

    def head_taken(self, source_id: str, now: timedelta) -> "WaitingList":
        """The server accepted the probe. That is progress, so every other wait starts again."""
        others = self.without(source_id).waiters
        return WaitingList(tuple(replace(waiter, since=now) for waiter in others))

    def reopened(self) -> "WaitingList":
        return WaitingList(tuple(replace(w, arrival=Arrival.NEWCOMER) for w in self.waiters))
