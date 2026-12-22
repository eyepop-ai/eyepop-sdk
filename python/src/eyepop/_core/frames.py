import json
from dataclasses import dataclass
from decimal import Decimal
from typing import Any, NoReturn, cast

from eyepop._core import wire

_CHUNK = b"\x01"
_COMBINED = b"\x02"


@dataclass(frozen=True, slots=True)
class TextFrame:
    text: str


@dataclass(frozen=True, slots=True)
class BinaryFrame:
    data: bytes


Frame = TextFrame | BinaryFrame


@dataclass(frozen=True, slots=True)
class Malformed:
    reason: str


def encode(command: wire.Command) -> TextFrame:
    # NaN and Infinity are not JSON, so they are refused here and not by the server.
    return TextFrame(json.dumps(command.to_json(), separators=(",", ":"), allow_nan=False))


def chunk(media: bytes) -> BinaryFrame:
    return BinaryFrame(_CHUNK + media)


def combined(header: wire.SetSource, media: bytes) -> BinaryFrame:
    text = encode(header).text.encode()
    return BinaryFrame(b"".join((_COMBINED, len(text).to_bytes(4, "big"), text, media)))


def decode(frame: Frame) -> wire.Message | Malformed:
    """Never raises. A type the SDK does not know is an unknown message, not a malformed one."""
    if isinstance(frame, BinaryFrame):
        return Malformed("the server sent a binary frame")
    try:
        value = json.loads(frame.text, parse_float=Decimal, parse_constant=_refuse_constant)
    # A number Decimal cannot hold is an ArithmeticError, and very deep nesting a RecursionError.
    except (ValueError, ArithmeticError, RecursionError):
        return Malformed("not JSON")
    if not isinstance(value, dict):
        return Malformed("not an object")
    fields = cast(dict[str, Any], value)
    tag = fields.get("type")
    if not isinstance(tag, str):
        return Malformed("no string type")
    message = wire.decode_message(fields)
    if isinstance(message, wire.UnknownMessage) and wire.is_known_message(fields):
        return Malformed(f"a {tag} message is missing a field or holds a wrong one")
    return message


def _refuse_constant(token: str) -> NoReturn:
    raise ValueError(f"{token} is not JSON")
