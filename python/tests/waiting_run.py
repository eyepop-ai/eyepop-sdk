"""Feeds random events through the step function, standing in for the shell and a legal server: one
that answers only a setSource that is out on the socket, and ends only a source it accepted."""

import json
from collections.abc import Iterator
from datetime import timedelta
from enum import Enum, auto
from io import BytesIO
from random import Random

from session import DROPPED, EMPTY_POP, START, STREAM, read_failure, refusal, upload, url, zeros

from eyepop._core import inputs, outputs, timers, wire
from eyepop._core.frames import BinaryFrame, Frame
from eyepop._core.machine import step
from eyepop._core.moment import Moment
from eyepop._core.settings import Settings
from eyepop._core.source import Mode, StreamContent
from eyepop._core.state import Phase, SendState, State
from eyepop.protocol import EndMessage, QueuedMessage

STEPS = 150


class Server(Enum):
    LEGAL = auto()
    REPEATS_ANSWERS = auto()
    """Also gives an answer again, and refuses a waiting source that is not being sent."""


class WaitingRun:
    def __init__(self, seed: int, server: Server) -> None:
        self.random = Random(seed)
        self.server = server
        self.state = State(Settings(waiting_limit=4, wait_bound=timedelta(seconds=90)))
        self.elapsed = timedelta(0)
        self.log: list[str] = []
        self.join_order: dict[str, int] = {}
        self.sent_twice: str | None = None
        self.forget_socket()

    def forget_socket(self) -> None:
        self.socket = self.state.epoch
        self.unanswered: list[str] = []
        self.accepted: list[str] = []
        self.answers: list[wire.Message] = []
        self.reads: list[outputs.ReadUpload] = []

    def go(self) -> Iterator["WaitingRun"]:
        """Yields itself after every step."""
        self.feed(inputs.SetPop(EMPTY_POP))
        self.feed(inputs.Exchanged(self.state.epoch, START + timedelta(days=1)))
        self.feed(inputs.Opened(self.state.epoch))
        for _ in range(STEPS):
            self.feed(self.next_input())
            yield self

    def is_being_sent(self, source_id: str) -> bool:
        return source_id in self.unanswered or any(
            read.source_id == source_id and read.extent is outputs.ReadExtent.WHOLE
            for read in self.reads
        )

    def feed(self, incoming: inputs.Input) -> None:
        self.elapsed += timedelta(milliseconds=self.random.randrange(20_000))
        self.log.append(f"{self.elapsed} {incoming}")
        moment = Moment(START + self.elapsed, self.elapsed, self.random.randrange(9) / 8)
        self.state, produced = step(self.state, incoming, moment)
        if self.state.epoch != self.socket:
            self.forget_socket()
        if isinstance(incoming, inputs.Received):
            self.note_answer(incoming.message)
        self.sent_twice = None
        for output in produced:
            self.note(output)
        self.reads = [r for r in self.reads if self.state.uploads.awaits(r.source_id, r.token)]

    def note(self, output: outputs.Output) -> None:
        match output:
            case outputs.Deliver(run_id, QueuedMessage()):
                self.join_order[run_id] = len(self.log)
            case outputs.ReadUpload():
                self.reads.append(output)
            case outputs.Send(frame):
                source_id = set_source_id(frame)
                if source_id is not None:
                    self.log.append(f"    sent setSource {source_id}")
                    if source_id in self.unanswered:
                        self.sent_twice = source_id
                    self.unanswered.append(source_id)
            case _:
                pass

    def note_answer(self, message: wire.Message) -> None:
        match message:
            case wire.Result(source_id):
                self.unanswered = [each for each in self.unanswered if each != source_id]
                self.accepted.append(source_id)
                self.answers.append(message)
            case wire.ErrorMessage(id=str(source_id)):
                self.unanswered = [each for each in self.unanswered if each != source_id]
                self.answers.append(message)
            case EndMessage(source_id):
                self.unanswered = [each for each in self.unanswered if each != source_id]
                self.accepted = [each for each in self.accepted if each != source_id]
            case _:
                pass

    def next_input(self) -> inputs.Input:
        chance = self.random
        if self.state.phase is not Phase.OPEN and chance.randrange(10) < 7:
            return self.progress()
        if self.server is Server.REPEATS_ANSWERS:
            if self.answers and chance.randrange(4) == 0:
                return self.heard(chance.choice(self.answers))
            if self.state.waiting and chance.randrange(6) == 0:
                waiter = chance.choice(self.state.waiting.waiters)
                return self.heard(refusal("overloaded", waiter.source_id))
        preempting = {s.id for s in self.state.sources if s.source.options.mode is Mode.PREEMPT}
        refusable = [each for each in self.unanswered if each not in preempting]
        match chance.randrange(21):
            case 0 | 1 | 2:
                return inputs.SetSource(url(live=chance.randrange(5) == 0))
            case 3:
                return inputs.SetSource(upload(zeros(chance.randrange(1, 100))))
            case 4:
                return inputs.SetSource(upload(StreamContent(BytesIO, length=10)))
            case 5:
                return inputs.SetSource(upload(STREAM))
            case 6 | 7 | 8 if refusable:
                return self.heard(refusal("queue_full", chance.choice(refusable)))
            case 9 | 10 if self.unanswered:
                return self.heard(wire.Result(chance.choice(self.unanswered)))
            case 11 if self.unanswered:
                return self.heard(refusal("overloaded", chance.choice(self.unanswered)))
            case 12 if self.unanswered:
                return self.heard(refusal("invalid_request", chance.choice(self.unanswered)))
            case 13 if self.state.sources:
                return inputs.StopSource(chance.choice(self.state.sources).id)
            case 14 if self.accepted:
                ended = chance.choice(self.accepted)
                return self.heard(EndMessage(ended, chance.choice(("eos", "stopped"))))
            case 15:
                return inputs.Failed(self.state.epoch, DROPPED)
            case 16:
                return inputs.SetSource(url(mode=Mode.PREEMPT))
            case 17 if self.reads:
                return self.answer_read(chance.choice(self.reads))
            case 18 if self.accepted:
                return self.heard(wire.Credit(chance.choice(self.accepted), 64))
            case 19 if self.state.waiting:
                # Not a legal answer: a waiting source is on the server only as the head.
                waiter = chance.choice(self.state.waiting.waiters)
                return self.heard(EndMessage(waiter.source_id, "eos"))
            case _:
                if self.state.timers.armed:
                    return inputs.Elapsed(chance.choice(self.state.timers.armed).id)
                return inputs.Failed(self.state.epoch, DROPPED)

    def progress(self) -> inputs.Input:
        match self.state.phase:
            case Phase.BACKING_OFF:
                return inputs.Elapsed(self.state.timers.armed[0].id)
            case Phase.CONNECTING:
                return inputs.Opened(self.state.epoch)
            case _:
                return inputs.SetSource(url())

    def heard(self, message: wire.Message) -> inputs.Input:
        return inputs.Received(self.state.epoch, message)

    def answer_read(self, read: outputs.ReadUpload) -> inputs.Input:
        if self.random.randrange(5) == 0:
            return read_failure(read, OSError("read failed"))
        data, last = bytes(min(read.count, 10)), self.random.randrange(3) == 0
        return inputs.UploadRead(read.epoch, read.source_id, read.token, data, last)


def set_source_id(frame: Frame) -> str | None:
    if isinstance(frame, BinaryFrame):
        if frame.data[0] != 2:
            return None
        command = json.loads(frame.data[5 : 5 + int.from_bytes(frame.data[1:5], "big")])
    else:
        command = json.loads(frame.text)
    return command["id"] if command["type"] == "setSource" else None


def stranded(run: WaitingRun) -> str | None:
    state = run.state
    waiting = [waiter.source_id for waiter in state.waiting.waiters]
    sources = {source.id: source for source in state.sources}
    if len(set(waiting)) != len(waiting):
        return "a source is in the waiting list twice"
    if not set(waiting) <= sources.keys():
        return "a waiting source is not an open source"
    if state.waiting.probe is not None and state.waiting.probe not in waiting:
        return "the probe is not in the waiting list"
    if any(sources[each].send is SendState.SENT_AGAIN for each in waiting):
        return "a waiting source is marked as sent again, so the head waits for itself"
    if state.phase is not Phase.OPEN or not waiting:
        return None
    probe = state.waiting.probe
    if probe is None:
        moves = state.timers.is_armed(timers.Waiting()) or any(
            source.send is SendState.SENT_AGAIN and run.is_being_sent(source.id)
            for source in state.sources
        )
    else:
        moves = run.is_being_sent(probe) or state.timers.is_armed(timers.Resend(probe))
    return None if moves else f"nothing will send the head (probe {probe})"


def out_of_order(run: WaitingRun) -> str | None:
    never_held = [source.id for source in run.state.waiting_sources() if not source.accepted]
    joined = [run.join_order[source_id] for source_id in never_held]
    return None if joined == sorted(joined) else f"sources are out of order: {never_held}"


def sent_twice(run: WaitingRun) -> str | None:
    return run.sent_twice and f"setSource {run.sent_twice} is sent again before its answer"
