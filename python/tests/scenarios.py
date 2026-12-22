"""Replays a scenario: feeds its inputs to the step function and compares what comes out."""

import json
from collections.abc import Callable
from datetime import UTC, datetime, timedelta
from io import BytesIO
from typing import Any, assert_never, cast

from behavior import Case, cause_of, failure_of, in_ms, load, ms

from eyepop._core import inputs, outputs, timers, wire
from eyepop._core.frames import TextFrame
from eyepop._core.machine import step
from eyepop._core.moment import Moment
from eyepop._core.settings import Settings
from eyepop._core.source import (
    Group,
    Member,
    Mode,
    Source,
    SourceOptions,
    StreamContent,
    Upload,
    Url,
)
from eyepop._core.state import Cancelled, SendState, State

START = datetime(2026, 1, 1, tzinfo=UTC)
SETTINGS = {
    "initialMs": "initial_delay",
    "capMs": "cap_delay",
    "healthyMs": "healthy_duration",
    "giveUpMs": "give_up_duration",
    "refreshMs": "token_margin",
    "silentMs": "liveness",
    "waitBoundMs": "wait_bound",
}

type Step = Callable[[State, inputs.Input, Moment], tuple[State, tuple[outputs.Output, ...]]]


def chain_of(scenario: Case) -> list[Case]:
    """The scenario after the ones it continues, earliest first."""
    by_name = {each["name"]: each for each in load("scenarios.json")}
    chain = [scenario]
    while "after" in chain[0]:
        earlier = by_name[chain[0]["after"]]
        assert earlier not in chain, "after leads back to a scenario of the chain"
        chain.insert(0, earlier)
    return chain


def problem(scenario: Case, step: Step = step) -> str | None:
    chain = chain_of(scenario)
    settings = [settings_of(each["settings"]) for each in chain if "settings" in each]
    replay = Replay(settings[0] if settings else Settings(), step)
    for each in chain:
        for number, written in enumerate(each["steps"], 1):
            if found := replay.problem(written):
                return f"{each['name']}, step {number}: {found}"
    return None


def settings_of(given: Case) -> Settings:
    durations: dict[str, Any] = {SETTINGS[k]: ms(v) for k, v in given.items() if k in SETTINGS}
    limit = given.get("waitingLimit", Settings().waiting_limit)
    return Settings(waiting_limit=limit, **durations)


class Replay:
    def __init__(self, settings: Settings, step: Step) -> None:
        self.state = State(settings)
        self.step = step
        self.at = timedelta(0)
        self.wall_jump = timedelta(0)
        self.epoch = 0
        self.timer_names: dict[int, str] = {}
        self.latest_timers: dict[str, int] = {}
        self.latest_reads: dict[str, outputs.ReadUpload] = {}

    def problem(self, written: Case) -> str | None:
        if "atMs" in written:
            self.at = ms(written["atMs"])
        self.wall_jump += ms(written.get("wallJumpMs", 0))
        moment = Moment(START + self.at + self.wall_jump, self.at, written.get("random", 0.5))
        incoming = self.input_of(written["in"], moment)

        self.state, produced = self.step(self.state, incoming, moment)

        self.remember(produced)
        out = [self.shown(output) for output in produced]
        if not out_matches(written["out"], out):
            return f"out is {json.dumps(out)}, want {json.dumps(written['out'])}"
        state = self.shown_state()
        if "state" in written and not matches(written["state"], state):
            return f"state is {json.dumps(state)}, want {json.dumps(written['state'])}"
        return None

    def input_of(self, given: Case, moment: Moment) -> inputs.Input:
        epoch = given.get("epoch", self.epoch)
        match given["kind"]:
            case "setPop":
                return inputs.SetPop(wire.Pop.from_json(given["pop"]))
            case "setSource":
                return inputs.SetSource(source_of(given))
            case "stopSource":
                return inputs.StopSource(given["id"])
            case "ping":
                return inputs.Ping()
            case "getGraph":
                return inputs.GetGraph("dot")
            case "quit":
                return inputs.Quit()
            case "message":
                return inputs.Received(epoch, wire.decode_message(given["message"]))
            case "failed":
                return inputs.Failed(epoch, failure_of(given["failure"]))
            case "exchanged":
                return inputs.Exchanged(epoch, moment.now + ms(given["expiresInMs"]))
            case "opened":
                return inputs.Opened(epoch)
            case "reading":
                return inputs.Reading(epoch)
            case "malformed":
                return inputs.Malformed(epoch, "not JSON")
            case "elapsed":
                return inputs.Elapsed(self.latest_timers[given["timer"]])
            case "uploadFailed":
                read = self.latest_reads[given["id"]]
                broken = OSError("the caller's stream failed")
                return inputs.UploadFailed(read.epoch, read.source_id, read.token, broken)
            case other:
                raise ValueError(f"unknown input kind {other}")

    def remember(self, produced: tuple[outputs.Output, ...]) -> None:
        armed = {timer.id: timer_name(timer.kind) for timer in self.state.timers.armed}
        for output in produced:
            match output:
                case outputs.Connect(epoch):
                    self.epoch = epoch
                case outputs.ReadUpload(source_id=source_id):
                    self.latest_reads[source_id] = output
                case outputs.StartTimer(timer_id):
                    # One the same step cancelled has no name a scenario can use.
                    name = armed.get(timer_id, "cancelled in the step that armed it")
                    self.timer_names[timer_id] = name
                    self.latest_timers[name] = timer_id
                case _:
                    pass

    def shown(self, output: outputs.Output) -> Case:
        match output:
            case outputs.Issued(issued_id):
                return {"kind": "issued", "id": issued_id}
            case outputs.Send(TextFrame(text)):
                return {"kind": "send", "command": json.loads(text)}
            case outputs.Send():
                raise ValueError("a scenario supplies no bytes, so no step sends a binary frame")
            case outputs.ReadUpload(source_id=source_id, extent=extent):
                whole = extent is outputs.ReadExtent.WHOLE
                return {"kind": "readUpload", "id": source_id, "whole": whole}
            case outputs.Deliver(run_id, message):
                return {"kind": "deliver", "run": run_id, "message": message.to_json()}
            case outputs.CloseRun(run_id, outcome):
                return {"kind": "closeRun", "run": run_id, **shown_outcome(outcome)}
            case outputs.Completed(command_id):
                return {"kind": "completed", "command": command_id}
            case outputs.CommandFailed(command_id, error):
                return {"kind": "commandFailed", "command": command_id, "error": cause_of(error)}
            case outputs.Connect(epoch, token):
                exchange = token is outputs.TokenUse.EXCHANGE
                return {"kind": "connect", "epoch": epoch, "exchange": exchange}
            case outputs.Accept(epoch):
                return {"kind": "accept", "epoch": epoch}
            case outputs.GoIdle(socket, reason):
                return {
                    "kind": "goIdle",
                    "socketFailed": socket is outputs.SocketHealth.FAILED,
                    "cause": shown_cause(reason),
                }
            case outputs.CloseSocket():
                return {"kind": "closeSocket"}
            case outputs.StartTimer(timer_id, delay):
                timer = self.timer_names[timer_id]
                return {"kind": "startTimer", "timer": timer, "delayMs": in_ms(delay)}
            case outputs.CancelTimer(timer_id):
                return {"kind": "cancelTimer", "timer": self.timer_names[timer_id]}
            case _:
                assert_never(output)

    def shown_state(self) -> Case:
        state = self.state
        error = state.diagnostics.last_error
        return {
            "phase": state.phase.value,
            "epoch": state.epoch,
            "reconnects": state.diagnostics.reconnects,
            "lastError": None if error is None else cause_of(error),
            "timers": [timer_name(timer.kind) for timer in state.timers.armed],
            "waiting": [waiter.source_id for waiter in state.waiting.waiters],
            "sources": [
                {
                    "id": source.id,
                    "cancelled": isinstance(source.stop, Cancelled),
                    "stopping": source.is_stopping,
                    "awaitingResend": source.send is SendState.AWAITING_RESEND,
                }
                for source in state.sources
            ],
        }


def source_of(given: Case) -> Source:
    options = SourceOptions(
        live=given.get("live", False),
        mode=Mode.PREEMPT if given.get("preempt") else Mode.QUEUE,
    )
    if "group" in given:
        return Source(Group(tuple(member_of(member) for member in given["group"])), options)
    return Source(member_of(given), options)


def member_of(given: Case) -> Member:
    if "upload" not in given:
        return Url(given.get("url", "https://example.com/a.jpg"))
    upload = given["upload"]
    return Upload(upload["contentType"], StreamContent(BytesIO, upload.get("length")))


def timer_name(kind: timers.TimerKind) -> str:
    match kind:
        case timers.Backoff():
            return "backoff"
        case timers.Liveness():
            return "liveness"
        case timers.Waiting():
            return "waiting"
        case timers.Resend(source_id):
            return f"resend:{source_id}"
        case _:
            assert_never(kind)


def shown_outcome(outcome: outputs.Outcome) -> Case:
    match outcome:
        case outputs.Finished():
            return {"error": None, "fromCaller": False}
        case outputs.Errored(error):
            return {"error": cause_of(error), "fromCaller": False}
        case outputs.StreamBroke():
            return {"error": None, "fromCaller": True}
        case _:
            assert_never(outcome)


def shown_cause(reason: outputs.IdleReason) -> Case | None:
    match reason:
        case outputs.ClosedByCaller() | outputs.ClosedAsIdle():
            return None
        case outputs.GaveUp(cause):
            return cause_of(cause)
        case _:
            assert_never(reason)


def out_matches(want: list[Case], got: list[Case]) -> bool:
    """Whether each written item can take an output of its own that it matches. The sends and the
    items marked ordered take theirs in the order written."""

    def assign(place: int, free: frozenset[int], last_ordered: int) -> bool:
        if place == len(want):
            return True
        item = {key: value for key, value in want[place].items() if key != "ordered"}
        is_ordered = want[place].get("ordered", False) or item["kind"] == "send"
        return any(
            matches(item, got[taken])
            and assign(place + 1, free - {taken}, taken if is_ordered else last_ordered)
            for taken in sorted(free)
            if not is_ordered or taken > last_ordered
        )

    return len(want) == len(got) and assign(0, frozenset(range(len(got))), -1)


def matches(want: Any, got: Any) -> bool:
    """An object by the keys it writes, an array element by element, null as null or absent."""
    if isinstance(want, dict):
        keys = cast(Case, want)
        return isinstance(got, dict) and all(
            matches(value, cast(Case, got).get(key)) for key, value in keys.items()
        )
    if isinstance(want, list):
        items = cast(list[Any], want)
        return (
            isinstance(got, list)
            and len(items) == len(cast(list[Any], got))
            and all(map(matches, items, cast(list[Any], got)))
        )
    # In Python True equals 1.
    return isinstance(want, bool) == isinstance(got, bool) and want == got
