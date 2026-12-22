"""What the shell tells the core."""

from dataclasses import dataclass
from datetime import datetime
from typing import Literal

from eyepop._core import wire
from eyepop._core.source import Source
from eyepop._core.supervision import Failure


@dataclass(frozen=True, slots=True)
class SetPop:
    pop: wire.Pop


@dataclass(frozen=True, slots=True)
class SetSource:
    source: Source


@dataclass(frozen=True, slots=True)
class StopSource:
    source_id: str


@dataclass(frozen=True, slots=True)
class GetGraph:
    format: Literal["dot", "png", "pdf"]
    verbose: bool | None = None


@dataclass(frozen=True, slots=True)
class Ping:
    pass


@dataclass(frozen=True, slots=True)
class Quit:
    pass


@dataclass(frozen=True, slots=True)
class Elapsed:
    timer_id: int


@dataclass(frozen=True, slots=True)
class Opened:
    epoch: int


@dataclass(frozen=True, slots=True)
class Exchanged:
    epoch: int
    expires_at: datetime


@dataclass(frozen=True, slots=True)
class Failed:
    epoch: int
    failure: Failure


@dataclass(frozen=True, slots=True)
class Reading:
    """The shell starts to wait for a frame."""

    epoch: int


@dataclass(frozen=True, slots=True)
class Received:
    epoch: int
    message: wire.Message


@dataclass(frozen=True, slots=True)
class Malformed:
    epoch: int
    reason: str


@dataclass(frozen=True, slots=True)
class UploadRead:
    """The answer to a ReadUpload, with its epoch, id and token."""

    epoch: int
    source_id: str
    token: int
    data: bytes
    last: bool


@dataclass(frozen=True, slots=True)
class UploadFailed:
    """The caller's own stream failed to open or to read."""

    epoch: int
    source_id: str
    token: int
    cause: Exception


FromCaller = SetPop | SetSource | StopSource | GetGraph | Ping | Quit
FromConnect = Opened | Exchanged
FromSocket = Reading | Received | Malformed | UploadRead | UploadFailed

# Stamped with the epoch of the connect that made it, never with the current one.
Bound = FromConnect | FromSocket | Failed

Input = FromCaller | Elapsed | Bound
