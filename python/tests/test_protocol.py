import json
from dataclasses import dataclass, field
from decimal import Decimal
from pathlib import Path
from typing import Any, cast

import pytest

from eyepop import protocol

# The decoders and the types of messages that are not public are internal to the generated module.
decode_command = protocol._decode_command  # pyright: ignore[reportPrivateUsage]
decode_message = protocol._decode_message  # pyright: ignore[reportPrivateUsage]
Result = protocol._Result  # pyright: ignore[reportPrivateUsage]
UnknownCommand = protocol._UnknownCommand  # pyright: ignore[reportPrivateUsage]
UnknownMessage = protocol._UnknownMessage  # pyright: ignore[reportPrivateUsage]

EXAMPLES = Path(__file__).resolve().parents[2] / "protocol" / "examples"


@dataclass(frozen=True)
class Case:
    union: str
    variant: str
    unchanged: bool
    file: str = ""
    name: str = ""
    text: str = ""
    keeps: str = ""
    rule: str = ""
    reason: str = ""
    diverges: dict[str, str] = field(default_factory=dict[str, str])

    @property
    def id(self) -> str:
        return self.file or self.name


CASES = [Case(**case) for case in json.loads((EXAMPLES / "decoding.json").read_text(encoding="utf-8"))]


def exact(text: str) -> Any:
    return json.loads(text, parse_float=Decimal)


def dumps(value: Any) -> str:
    if isinstance(value, dict):
        obj = cast(dict[str, Any], value)
        return "{" + ",".join(f"{json.dumps(key)}:{dumps(item)}" for key, item in obj.items()) + "}"
    if isinstance(value, list):
        return "[" + ",".join(dumps(item) for item in cast(list[Any], value)) + "]"
    if isinstance(value, Decimal):
        return str(value)
    return json.dumps(value, allow_nan=False)


def same(a: Any, b: Any) -> bool:
    if isinstance(a, dict) and isinstance(b, dict):
        x, y = cast(dict[str, Any], a), cast(dict[str, Any], b)
        return x.keys() == y.keys() and all(same(x[key], y[key]) for key in x)
    if isinstance(a, list) and isinstance(b, list):
        x, y = cast(list[Any], a), cast(list[Any], b)
        return len(x) == len(y) and all(same(i, j) for i, j in zip(x, y, strict=True))
    if isinstance(a, bool) or isinstance(b, bool):
        return isinstance(a, bool) and isinstance(b, bool) and a == b
    return a == b


def problem(case: Case) -> str | None:
    text = (EXAMPLES / case.file).read_text(encoding="utf-8") if case.file else case.text
    decode = decode_command if case.union == "command" else decode_message
    value = decode(exact(text))
    encoded = dumps(value.to_json())
    unknown = isinstance(value, UnknownCommand | UnknownMessage)
    variant = "Unknown" if unknown else value.to_json()["type"]
    if variant != case.variant:
        return f"decoded to {variant}, want {case.variant}"
    if same(exact(encoded), exact(text)) != case.unchanged:
        return f"encoded {encoded}, want unchanged = {case.unchanged}"
    if case.keeps not in encoded:
        return f"encoded {encoded}, want it to contain {case.keeps}"
    return None


def test_every_decoding_case_is_found():
    # An independent count catches a dropped case; the floor catches cases deleted from the file.
    assert len(CASES) == (EXAMPLES / "decoding.json").read_text(encoding="utf-8").count('"union"')
    assert len(CASES) >= 100


@pytest.mark.parametrize("case", CASES, ids=[case.id for case in CASES])
def test_a_decoding_case_has_its_stated_outcome(case: Case):
    found = problem(case)

    rule = f"wire rule {case.rule}: " if case.rule else ""
    reason = case.diverges.get("python")
    if reason is not None:
        assert found is not None, (
            f"{rule}passes but is a known Python divergence ({reason}); remove it"
        )
    else:
        assert found is None, f"{rule}{found}"


def test_a_string_length_counts_code_points():
    length = protocol._LENGTH  # pyright: ignore[reportPrivateUsage]

    assert (length("\U0001f600"), length("e\u0301")) == (1, 2)


@pytest.mark.parametrize("bad", ["NaN", "sNaN", "Infinity"])
def test_a_decimal_that_is_not_finite_decodes_to_unknown(bad: str):
    credit = decode_message({"type": "credit", "id": "c1", "bytes": Decimal(bad)})
    camera = decode_command(
        {"type": "setSource", "id": "s1", "url": "u", "camera": {"hfovDegrees": Decimal(bad)}}
    )

    assert isinstance(credit, UnknownMessage)
    assert isinstance(camera, UnknownCommand)


def test_an_unknown_field_keeps_a_nan_token():
    value = decode_message(json.loads('{"type":"result","id":"r1","score":NaN}'))

    assert isinstance(value, Result)
    assert json.dumps(value.to_json()) == '{"type": "result", "id": "r1", "score": NaN}'


def test_an_infinite_integer_field_decodes_to_unknown():
    value = decode_message(json.loads('{"type":"credit","id":"c1","bytes":Infinity}'))

    assert isinstance(value, UnknownMessage)
