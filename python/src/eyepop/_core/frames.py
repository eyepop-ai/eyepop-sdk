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
    """Raises ValueError for a value that JSON cannot hold or that nests too deep for the wire."""
    return TextFrame(_written(command.to_json(), wire.MAX_LEVELS))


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


def _written(value: object, levels: int) -> str:
    # Not json.dumps for the whole tree: it refuses a Decimal, which is what `decode` reads.
    match value:
        case dict() | list() | tuple() if levels == 0:
            raise ValueError(f"nested deeper than {wire.MAX_LEVELS} levels")
        case dict():
            pairs = cast(dict[object, object], value).items()
            members = (f"{_key(key)}:{_written(each, levels - 1)}" for key, each in pairs)
            return "{" + ",".join(members) + "}"
        case list() | tuple():
            elements = (_written(each, levels - 1) for each in cast(list[object], value))
            return "[" + ",".join(elements) + "]"
        case Decimal() if value.is_finite():
            return str(value)
        case str() | int() | float() | None:
            return json.dumps(value, allow_nan=False)
        case _:
            raise ValueError(f"a {type(value).__name__} is not JSON")


def _key(key: object) -> str:
    if not isinstance(key, str):
        raise ValueError(f"a {type(key).__name__} is not a JSON key")
    return json.dumps(key)
