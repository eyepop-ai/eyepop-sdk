"""Drives the step function by hand, standing in for the shell."""

import json
from datetime import UTC, datetime, timedelta
from io import BytesIO
from typing import Any

from eyepop._core import inputs, outputs, timers, wire
from eyepop._core.errors import ErrorInfo
from eyepop._core.frames import TextFrame
from eyepop._core.machine import step
from eyepop._core.moment import Moment
from eyepop._core.settings import Settings
from eyepop._core.source import (
    BytesContent,
    Mode,
    Source,
    SourceOptions,
    StreamContent,
    Upload,
    UploadContent,
    Url,
)
from eyepop._core.state import Phase, State
from eyepop._core.supervision import Failure, SocketClosed

START = datetime(2026, 1, 1, tzinfo=UTC)
EMPTY_POP = wire.Pop(components=[])
ANOTHER_POP = wire.Pop.from_json({"components": [{"type": "source"}]})
DROPPED = SocketClosed(1001)
STREAM = StreamContent(BytesIO)


def url(*, live: bool = False, mode: Mode = Mode.QUEUE) -> Source:
    return Source(Url("https://example.com/a.jpg"), SourceOptions(live=live, mode=mode))


def upload(content: UploadContent, *, live: bool = False) -> Source:
    return Source(Upload("image/jpeg", content), SourceOptions(live=live))


def zeros(length: int) -> BytesContent:
    return BytesContent(bytes(length))


def refusal(code: str, about: str | None) -> wire.ErrorMessage:
    return wire.ErrorMessage(code, "no", about)


def read_answer(
    read: outputs.ReadUpload, data: bytes = b"", *, last: bool = False
) -> inputs.UploadRead:
    return inputs.UploadRead(read.epoch, read.source_id, read.token, data, last)


def read_failure(read: outputs.ReadUpload, cause: Exception) -> inputs.UploadFailed:
    return inputs.UploadFailed(read.epoch, read.source_id, read.token, cause)


class Session:
    def __init__(self, settings: Settings | None = None) -> None:
        self.state = State(settings or Settings())
        self.elapsed = timedelta(0)
        self.out: tuple[outputs.Output, ...] = ()

    @classmethod
    def opened(cls, settings: Settings | None = None) -> "Session":
        """An open socket, a token that lasts an hour and an empty pop applied. The next id is 2."""
        session = cls(settings)
        session.feed(inputs.SetPop(EMPTY_POP))
        session.exchanged(timedelta(hours=1))
        session.open()
        session.hear(wire.Result("1"))
        return session

    @property
    def now(self) -> datetime:
        return START + self.elapsed

    def feed(self, incoming: inputs.Input, *, after: float = 0, random: float = 0.5) -> None:
        self.elapsed += timedelta(seconds=after)
        moment = Moment(self.now, self.elapsed, random)
        self.state, self.out = step(self.state, incoming, moment)

    def exchanged(self, lifetime: timedelta) -> None:
        self.feed(inputs.Exchanged(self.state.epoch, self.now + lifetime))

    def open(self, *, after: float = 0) -> None:
        self._end_backoff()
        self.feed(inputs.Opened(self.state.epoch), after=after)

    def hear(self, message: wire.Message, *, after: float = 0, random: float = 0.5) -> None:
        self.feed(inputs.Received(self.state.epoch, message), after=after, random=random)

    def read(self, *, after: float = 0) -> None:
        self.feed(inputs.Reading(self.state.epoch), after=after)

    def fail(self, failure: Failure, *, after: float = 0, random: float = 0.5) -> None:
        self._end_backoff()
        self.feed(inputs.Failed(self.state.epoch, failure), after=after, random=random)

    def elapse(self, kind: timers.TimerKind, *, after: float = 0) -> None:
        self.feed(inputs.Elapsed(self.timer(kind)), after=after)

    def run(self, source: Source) -> str:
        self.feed(inputs.SetSource(source))
        return self.issued()

    def command(self, incoming: inputs.SetPop | inputs.GetGraph | inputs.Ping) -> str:
        self.feed(incoming)
        return self.issued()

    def timer(self, kind: timers.TimerKind) -> int:
        return self.only([timer.id for timer in self.state.timers.armed if timer.kind == kind])

    def of[T: outputs.Output](self, kind: type[T]) -> list[T]:
        return [output for output in self.out if isinstance(output, kind)]

    def one[T: outputs.Output](self, kind: type[T]) -> T:
        return self.only(self.of(kind))

    def issued(self) -> str:
        return self.one(outputs.Issued).id

    def sent(self) -> list[dict[str, Any]]:
        """The text frames of the last step."""
        frames = [send.frame for send in self.of(outputs.Send)]
        return [json.loads(frame.text) for frame in frames if isinstance(frame, TextFrame)]

    def sent_types(self) -> list[str]:
        return [command["type"] for command in self.sent()]

    def run_error(self) -> ErrorInfo:
        outcome = self.one(outputs.CloseRun).outcome
        assert isinstance(outcome, outputs.Errored)
        return outcome.error

    def connect_delay(self) -> timedelta | None:
        """Zero for a connect at once, None when the last step asked for none."""
        if self.of(outputs.Connect):
            return timedelta(0)
        if self.state.phase is not Phase.BACKING_OFF:
            return None
        timer_id = self.timer(timers.Backoff())
        return self.only([t.delay for t in self.of(outputs.StartTimer) if t.timer_id == timer_id])

    def _end_backoff(self) -> None:
        if self.state.phase is Phase.BACKING_OFF:
            self.elapse(timers.Backoff())

    @staticmethod
    def only[T](found: list[T]) -> T:
        assert len(found) == 1, found
        return found[0]
