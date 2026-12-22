"""What the core asks of the shell, which carries the outputs out in order."""

from dataclasses import dataclass
from datetime import timedelta
from enum import Enum, auto

from eyepop._core import wire
from eyepop._core.errors import ErrorInfo
from eyepop._core.frames import Frame
from eyepop._core.source import UploadContent
from eyepop.protocol import RunMessage


@dataclass(frozen=True, slots=True)
class Issued:
    """The id of the command or Run the input made."""

    id: str


@dataclass(frozen=True, slots=True)
class Completed:
    command_id: str
    answer: wire.Result | wire.Pong


@dataclass(frozen=True, slots=True)
class CommandFailed:
    command_id: str
    error: ErrorInfo


@dataclass(frozen=True, slots=True)
class Deliver:
    run_id: str
    message: RunMessage


@dataclass(frozen=True, slots=True)
class Finished:
    """The server ended the Run, or the caller cancelled it."""


@dataclass(frozen=True, slots=True)
class Errored:
    error: ErrorInfo


@dataclass(frozen=True, slots=True)
class StreamBroke:
    """The caller's own upload stream failed. Not an error of the SDK, so never its last error."""

    cause: Exception


Outcome = Finished | Errored | StreamBroke


@dataclass(frozen=True, slots=True)
class CloseRun:
    run_id: str
    outcome: Outcome


@dataclass(frozen=True, slots=True)
class Send:
    frame: Frame


class ReadExtent(Enum):
    WHOLE = auto()
    CHUNK = auto()


@dataclass(frozen=True, slots=True)
class ReadUpload:
    """Read up to `count` bytes, or all of them for WHOLE. The answer echoes the epoch, the id
    and the token, which tells a source sent again from its earlier send."""

    epoch: int
    source_id: str
    token: int
    member: int | None
    content: UploadContent
    count: int
    extent: ReadExtent


class TokenUse(Enum):
    HELD = auto()
    EXCHANGE = auto()


@dataclass(frozen=True, slots=True)
class Connect:
    epoch: int
    token: TokenUse


@dataclass(frozen=True, slots=True)
class Accept:
    """Keep the socket that opened. Without this the shell closes it."""

    epoch: int


@dataclass(frozen=True, slots=True)
class CloseSocket:
    pass


class SocketHealth(Enum):
    USABLE = auto()
    """Flush what was sent before closing."""
    FAILED = auto()
    """Close without flushing."""


@dataclass(frozen=True, slots=True)
class ClosedByCaller:
    pass


@dataclass(frozen=True, slots=True)
class ClosedAsIdle:
    """The server closed a socket nobody was using."""


@dataclass(frozen=True, slots=True)
class GaveUp:
    cause: ErrorInfo


IdleReason = ClosedByCaller | ClosedAsIdle | GaveUp


@dataclass(frozen=True, slots=True)
class GoIdle:
    """Let go of the socket or the connect in flight, and stay without one."""

    socket: SocketHealth
    reason: IdleReason


@dataclass(frozen=True, slots=True)
class StartTimer:
    timer_id: int
    delay: timedelta


@dataclass(frozen=True, slots=True)
class CancelTimer:
    timer_id: int


Output = (
    Issued
    | Completed
    | CommandFailed
    | Deliver
    | CloseRun
    | Send
    | ReadUpload
    | Connect
    | Accept
    | CloseSocket
    | GoIdle
    | StartTimer
    | CancelTimer
)
