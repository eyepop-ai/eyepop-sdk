import json
import random
from typing import Any

import pytest
from behavior import EXAMPLES, Case, cases, load

from eyepop._core import wire
from eyepop._core.errors import ErrorInfo, ErrorKind
from eyepop._core.frames import BinaryFrame, Malformed, TextFrame, chunk, combined, decode, encode
from eyepop.protocol import ReconnectingMessage, RetryingMessage

VALID = EXAMPLES / "valid"
SDK_VALID = EXAMPLES / "sdk" / "valid"
MESSAGES = [path.read_text(encoding="utf-8") for path in sorted(VALID.glob("message-*.json"))]


def named(pattern: str) -> list[str]:
    found = sorted(path.name for path in SDK_VALID.glob(pattern))
    assert found
    return found


def split(frame: BinaryFrame) -> tuple[int, Any, bytes]:
    kind, rest = frame.data[0], frame.data[1:]
    if kind == 1:
        return kind, None, rest
    end = 4 + int.from_bytes(rest[:4], "big")
    return kind, json.loads(rest[4:end]), rest[end:]


@cases("uploadFrames.json")
def test_an_upload_frame_has_the_layout_of_its_case(case: Case):
    media = bytes.fromhex(case["media"])
    if case["kind"] == "chunk":
        assert chunk(media) == BinaryFrame(bytes.fromhex(case["frame"]))
    else:
        assert split(combined(wire.SetSource.from_json(case["header"]), media)) == (
            2,
            case["header"],
            media,
        )


def test_a_command_that_json_cannot_hold_is_refused():
    pop = wire.Pop.from_json({"components": [{"type": "source", "threshold": float("nan")}]})

    with pytest.raises(ValueError):
        encode(wire.SetPop("1", pop))


@pytest.mark.parametrize("text", MESSAGES)
def test_a_valid_message_decodes_to_a_known_one(text: str):
    assert not isinstance(decode(TextFrame(text)), Malformed | wire.UnknownMessage)


@pytest.mark.parametrize(
    "kind", ["from-the-future", "reconnecting", "reconnected", "queued", "retrying"]
)
def test_a_type_the_server_should_not_send_is_unknown_not_malformed(kind: str):
    assert isinstance(decode(TextFrame(json.dumps({"type": kind}))), wire.UnknownMessage)


def test_a_message_that_lacks_a_field_is_malformed_for_every_known_type():
    tags = {json.loads(text)["type"] for text in MESSAGES} - {"done"}
    assert len(tags) == 10

    decoded = [decode(TextFrame(json.dumps({"type": tag}))) for tag in sorted(tags)]

    assert all(isinstance(message, Malformed) for message in decoded)


@pytest.mark.parametrize(
    "text",
    [
        "not json",
        "",
        "[1,2]",
        "42",
        '{"id":"s1"}',
        '{"type":7}',
        '{"type":["end"]}',
        '{"type":"send","id":"s1","credit":"many"}',
        '{"type":"result","id":"r1","score":NaN}',
        '{"type":"result","id":"r1","score":-Infinity}',
        '{"type":"result","id":"r1","score":' + "9" * 5000 + "}",
        '{"type":"result","id":"r1","score":0e999999999999999999999}',
        '{"type":"result","id":"\\ud800"}',
        "[" * 100_000 + "]" * 100_000,
    ],
    ids=lambda text: text[:40],
)
def test_text_that_is_not_a_message_is_malformed(text: str):
    assert isinstance(decode(TextFrame(text)), Malformed)


def test_a_binary_frame_from_the_server_is_malformed():
    assert isinstance(decode(BinaryFrame(b"\x01\x02")), Malformed)


def test_an_unknown_message_nested_a_few_hundred_levels_is_not_malformed():
    nested = "[" * 500 + "]" * 500

    decoded = decode(TextFrame(f'{{"type":"from-the-future","extra":{nested}}}'))

    assert isinstance(decoded, wire.UnknownMessage)


def test_an_integer_past_the_range_of_a_double_keeps_its_exact_value():
    decoded = decode(TextFrame('{"type":"credit","id":"c1","bytes":9007199254740993.0}'))

    assert decoded == wire.Credit("c1", 9007199254740993)


def test_decode_never_raises_on_truncated_or_mutated_frames():
    chosen = random.Random(20241125)
    for text in MESSAGES:
        for cut in range(0, len(text), 3):
            decode(TextFrame(text[:cut]))
        for _ in range(200):
            place = chosen.randrange(len(text))
            other = chr(chosen.randrange(0x250))
            decode(TextFrame(text[:place] + other + text[place + 1 :]))


@pytest.mark.parametrize("file", named("reconnecting-*.json"))
def test_a_reconnecting_message_built_from_an_error_writes_the_example(file: str):
    example: Case = json.loads((SDK_VALID / file).read_text(encoding="utf-8"))
    cause = example["cause"]
    error = ErrorInfo(
        ErrorKind(cause["kind"]),
        "unused",
        status=cause.get("status"),
        close_code=cause.get("closeCode"),
        error_code=cause.get("errorCode"),
    )

    message = ReconnectingMessage(error.to_cause(), example["attempt"], example["delay"])

    assert message.to_json() == example


@pytest.mark.parametrize("file", named("retrying-*.json"))
def test_a_retrying_message_writes_the_example(file: str):
    example: Case = json.loads((SDK_VALID / file).read_text(encoding="utf-8"))

    message = RetryingMessage(
        example["reason"],
        example["attempt"],
        example["delay"],
        error_code=example.get("errorCode"),
        message=example.get("message"),
    )

    assert message.to_json() == example


def test_the_fixture_of_upload_frames_has_both_kinds():
    assert {case["kind"] for case in load("uploadFrames.json")} == {"chunk", "combined"}
