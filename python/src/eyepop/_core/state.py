from dataclasses import dataclass, replace
from datetime import timedelta
from enum import Enum, auto

from eyepop._core import wire
from eyepop._core.credential import Credential
from eyepop._core.diagnostics import Diagnostics
from eyepop._core.errors import ErrorInfo
from eyepop._core.listening import Listening
from eyepop._core.series import ReconnectSeries
from eyepop._core.settings import Settings
from eyepop._core.source import Source
from eyepop._core.timers import TimerTable
from eyepop._core.uploads import Uploads
from eyepop._core.waiting_list import WaitingList


class Phase(Enum):
    IDLE = "idle"
    CONNECTING = "connecting"
    BACKING_OFF = "backingOff"
    OPEN = "open"
    CLOSED = "closed"


class SendState(Enum):
    SENT = auto()
    """Sent, or held until it can be."""
    SENT_AGAIN = auto()
    """Sent on a new socket or after a delay, and unanswered. The waiting list waits for it."""
    AWAITING_RESEND = auto()


@dataclass(frozen=True, slots=True)
class Cancelled:
    pass


@dataclass(frozen=True, slots=True)
class StreamFailed:
    cause: Exception


@dataclass(frozen=True, slots=True)
class OpenSource:
    id: str
    source: Source
    send: SendState = SendState.SENT
    accepted: bool = False
    """The server answered for it, so it has held a slot there."""
    stop: Cancelled | StreamFailed | None = None

    @property
    def is_live(self) -> bool:
        return self.source.options.live

    @property
    def is_stopping(self) -> bool:
        return self.stop is not None


class Issuer(Enum):
    CALLER = auto()
    RECONNECT = auto()
    """Sent by the core to set the pop again, so nobody waits for its answer."""


@dataclass(frozen=True, slots=True)
class PendingCommand:
    command: wire.SetPop | wire.GetGraph | wire.Ping
    issuer: Issuer = Issuer.CALLER

    @property
    def id(self) -> str:
        return self.command.id


@dataclass(frozen=True, slots=True)
class State:
    settings: Settings = Settings()
    phase: Phase = Phase.IDLE
    epoch: int = 0
    """Counts the requests to open a socket."""
    next_id: int = 1
    """Commands and Runs share one counter, so no id repeats."""
    pop: wire.Pop | None = None
    """The pop that last applied."""
    pop_error: ErrorInfo | None = None
    """Why no pop is held. Other commands fail with it until a setPop is issued."""
    pending: tuple[PendingCommand, ...] = ()
    sources: tuple[OpenSource, ...] = ()
    waiting: WaitingList = WaitingList()
    uploads: Uploads = Uploads()
    timers: TimerTable = TimerTable()
    credential: Credential = Credential()
    listening: Listening = Listening()
    series: ReconnectSeries = ReconnectSeries()
    diagnostics: Diagnostics = Diagnostics()

    def source(self, source_id: str) -> OpenSource | None:
        return next((source for source in self.sources if source.id == source_id), None)

    def sent_source(self, source_id: str) -> OpenSource | None:
        """The source, unless a message for it can only answer an earlier send."""
        source = self.source(source_id)
        return None if source and source.send is SendState.AWAITING_RESEND else source

    def waiting_sources(self) -> tuple[OpenSource, ...]:
        """In the order of the waiting list."""
        by_id = {source.id: source for source in self.sources}
        return tuple(by_id[waiter.source_id] for waiter in self.waiting.waiters)

    def pending_command(self, command_id: str | None) -> PendingCommand | None:
        return next((pending for pending in self.pending if pending.id == command_id), None)

    def pending_set_pop(self) -> PendingCommand | None:
        return next((p for p in self.pending if isinstance(p.command, wire.SetPop)), None)

    def attempt(self, now: timedelta) -> int:
        """Failures of the series so far; none after a healthy period on an open socket."""
        healthy = self.series.healthy_since
        if (
            self.phase is Phase.OPEN
            and healthy is not None
            and now - healthy >= self.settings.healthy_duration
        ):
            return 0
        return self.series.attempt

    def series_start(self, now: timedelta) -> timedelta:
        """When the series began that a failure now belongs to, for the give-up limit."""
        since = self.series.reconnecting_since
        # A first connect counts from its request, even before its first failure.
        starts_now = self.phase is Phase.OPEN and self.attempt(now) == 0
        return now if since is None or starts_now else since

    def with_source(self, changed: OpenSource) -> "State":
        return replace(
            self, sources=tuple(changed if s.id == changed.id else s for s in self.sources)
        )

    def without_resends(self) -> "State":
        """The timers of resends go with the socket: their sources wait for the next one."""
        return replace(
            self,
            sources=tuple(
                replace(source, send=SendState.SENT)
                if source.send is SendState.AWAITING_RESEND
                else source
                for source in self.sources
            ),
        )

    def without_source(self, source_id: str) -> "State":
        return replace(
            self,
            sources=tuple(source for source in self.sources if source.id != source_id),
            waiting=self.waiting.without(source_id),
        )

    def without_pending(self, command_id: str) -> "State":
        return replace(self, pending=tuple(p for p in self.pending if p.id != command_id))
