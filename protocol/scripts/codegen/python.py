import keyword
from dataclasses import dataclass

from .model import length_code, Always, Array, Const, Constrained, Enum, Field, Free, Key, Model, Naming, Object, Ref, Tag, Type, Union, Variant, Wire, is_number

HEADER = '''# Generated from protocol/schema by protocol/scripts/generate.py. Do not edit.
# An internal type's decoder is named with a leading underscore and used by the SDK's other modules, not here.
# pyright: reportUnusedFunction=false
from __future__ import annotations

import copy
import math
from collections.abc import Callable, Iterable, Mapping, Sequence
from decimal import Decimal
from dataclasses import dataclass, field
from typing import Any, Literal, cast

_Variants = Sequence[tuple[Callable[[dict[str, Any]], bool], Callable[[Any], Any]]]


def _object(value: Any) -> dict[str, Any]:
    if not isinstance(value, dict):
        raise ValueError(f"expected an object, got {type(value).__name__}")
    return cast(dict[str, Any], value)


def _required(obj: dict[str, Any], key: str, parse: Callable[[Any], Any]) -> Any:
    if key not in obj:
        raise ValueError(f"missing {key}")
    return parse(obj[key])


def _optional(obj: dict[str, Any], key: str, parse: Callable[[Any], Any]) -> Any:
    return parse(obj[key]) if key in obj else None


def _string(value: Any) -> str:
    if not isinstance(value, str):
        raise ValueError(f"expected a string, got {type(value).__name__}")
    return value


def _integer(value: Any) -> int:
    if isinstance(value, bool) or not isinstance(value, int | float | Decimal):
        raise ValueError(f"expected an integer, got {type(value).__name__}")
    if isinstance(value, Decimal) and not value.is_finite():
        raise ValueError(f"{value} is not finite")
    if not _INTEGER_MINIMUM <= value <= _INTEGER_MAXIMUM or int(value) != value:
        raise ValueError(f"{value} is not an integer from {_INTEGER_MINIMUM} to {_INTEGER_MAXIMUM}")
    return int(value)


def _number(value: Any) -> float:
    if isinstance(value, bool) or not isinstance(value, int | float | Decimal):
        raise ValueError(f"expected a number, got {type(value).__name__}")
    try:
        number = float(value)
    except OverflowError:
        number = math.inf
    if not math.isfinite(number):
        raise ValueError(f"{value} is not a finite double")
    return value if isinstance(value, int) else number


def _boolean(value: Any) -> bool:
    if not isinstance(value, bool):
        raise ValueError(f"expected a boolean, got {type(value).__name__}")
    return value


def _free(value: Any) -> dict[str, Any]:
    return copy.deepcopy(_object(value))


def _limit(
    parse: Callable[[Any], Any],
    minimum: float | None = None,
    exclusive_minimum: float | None = None,
    exclusive_maximum: float | None = None,
    min_length: int | None = None,
) -> Callable[[Any], Any]:
    def checked(value: Any) -> Any:
        parsed = parse(value)
        if minimum is not None and parsed < minimum:
            raise ValueError(f"{parsed} is below {minimum}")
        if exclusive_minimum is not None and parsed <= exclusive_minimum:
            raise ValueError(f"{parsed} is not above {exclusive_minimum}")
        if exclusive_maximum is not None and parsed >= exclusive_maximum:
            raise ValueError(f"{parsed} is not below {exclusive_maximum}")
        if min_length is not None and _LENGTH(parsed) < min_length:
            raise ValueError(f"shorter than {min_length}")
        return parsed

    return checked


def _exactly_one(obj: dict[str, Any], keys: Sequence[str]) -> None:
    present = [key for key in keys if key in obj]
    if len(present) != 1:
        raise ValueError(f"expected exactly one of {list(keys)}, got {present}")


def _const(expected: str) -> Callable[[Any], str]:
    def parse(value: Any) -> str:
        if value != expected:
            raise ValueError(f"expected {expected!r}, got {value!r}")
        return expected

    return parse


def _enum(allowed: Sequence[str]) -> Callable[[Any], str]:
    def parse(value: Any) -> str:
        if value not in allowed:
            raise ValueError(f"expected one of {list(allowed)}, got {value!r}")
        return value

    return parse


def _array(item: Callable[[Any], Any]) -> Callable[[Any], list[Any]]:
    def parse(value: Any) -> list[Any]:
        if not isinstance(value, list):
            raise ValueError(f"expected an array, got {type(value).__name__}")
        return [item(element) for element in cast(list[Any], value)]

    return parse


# One value that cannot be read must not fail the message that holds it: the fallback keeps the raw JSON.
def _tolerant(parse: Callable[[Any], Any], empty: Callable[[Any], Any]) -> Callable[[Any], Any]:
    def read(value: Any) -> Any:
        try:
            return parse(value)
        except ValueError:
            return empty(value)

    return read


def _tag(expected: str) -> Callable[[dict[str, Any]], bool]:
    return lambda obj: obj.get("type") == expected


def _key(name: str, selectors: Sequence[str]) -> Callable[[dict[str, Any]], bool]:
    def matches(obj: dict[str, Any]) -> bool:
        if name in obj:
            _exactly_one(obj, selectors)
        return name in obj

    return matches


def _always(obj: dict[str, Any]) -> bool:
    return True


def _within(value: Any, levels: int) -> bool:
    children: Iterable[Any]
    if isinstance(value, dict):
        children = cast(dict[str, Any], value).values()
    elif isinstance(value, list):
        children = cast(list[Any], value)
    else:
        return True
    return levels > 0 and all(_within(child, levels - 1) for child in children)


def _unicode(value: Any) -> bool:
    if isinstance(value, str):
        try:
            value.encode("utf-8")
        except UnicodeEncodeError:
            return False
        return True
    if isinstance(value, dict):
        return all(_unicode(key) and _unicode(item) for key, item in cast(dict[str, Any], value).items())
    if isinstance(value, list):
        return all(_unicode(item) for item in cast(list[Any], value))
    return True


def _put_number(out: dict[str, Any], key: str, number: float) -> None:
    current = out.get(key)
    if isinstance(current, int | float | Decimal) and not isinstance(current, bool):
        try:
            if float(current) == number:
                return
        except (OverflowError, ValueError):
            pass
    out[key] = number


def _dispatch(value: Any, variants: _Variants) -> Any:
    obj = _object(value)
    for matches, parse in variants:
        if matches(obj):
            return parse(obj)
    raise ValueError("no variant matches")


def _dump(value: Any) -> Any:
    if hasattr(value, "to_json"):
        return value.to_json()
    if isinstance(value, dict):
        return copy.deepcopy(cast(dict[str, Any], value))
    if isinstance(value, list):
        return [_dump(element) for element in cast(list[Any], value)]
    return value

'''

PY_TYPES = {"string": "str", "integer": "int", "number": "float", "boolean": "bool"}
LENGTHS = {"code point": "len"}


def field_name(name: str) -> str:
    return name + "_" if keyword.iskeyword(name) else name


# The model features this emitter implements; `generate` refuses to run it for schemas that use one it does not list.
FEATURES = frozenset(
    {"tolerant", "visibility", "integer", "number", "length", "exactly one", "depth", "duplicate keys", "unicode"}
)
MEMBERS = frozenset({"raw", "from_json", "to_json", "field", "dict", "staticmethod"})
NAMING = Naming(field=lambda owner, name: field_name(name), reserved=lambda field, fields: MEMBERS)


@dataclass(frozen=True)
class Names:
    """What the emitters need to spell a type: which names are unions, and which are internal (a leading `_`)."""

    unions: frozenset[str] = frozenset()
    internal: frozenset[str] = frozenset()

    def prefix(self, name: str) -> str:
        return "_" if name in self.internal else ""

    def type(self, name: str) -> str:
        return self.prefix(name) + name

    def decoder(self, name: str) -> str:
        return f"{self.prefix(name)}decode_{name.lower()}"


def emit(model: Model) -> str:
    names = Names(
        frozenset(u.name for u in model.unions),
        frozenset(n for n in [o.name for o in model.objects] + [u.name for u in model.unions] if not model.is_public(n)),
    )
    parts = [emit_object(obj, names) for obj in model.objects] + [emit_union(u, names) for u in model.unions]
    return HEADER + "\n" + constants(model.wire) + "\n" + "\n\n".join(parts) + "\n"


def constants(wire: Wire) -> str:
    return (
        f"_INTEGER_MINIMUM = {wire.integer_minimum}\n_INTEGER_MAXIMUM = {wire.integer_maximum}\n"
        f"_MAX_DEPTH = {wire.max_depth}\n_LENGTH = {length_code(LENGTHS, wire)}\n"
    )


def annotation(type_: Type, names: Names) -> str:
    match type_:
        case Constrained(kind):
            return PY_TYPES[kind]
        case Const(value):
            return f"Literal[{value!r}]"
        case Enum(values, _):
            return f"Literal[{', '.join(repr(v) for v in values)}]"
        case Free():
            return "Mapping[str, Any]"
        case Array(item):
            return f"list[{annotation(item, names)}]"
        case Ref(name):
            return names.type(name)
        case _:
            return PY_TYPES[type_]


def parser(type_: Type, names: Names) -> str:
    match type_:
        case Constrained(kind, minimum, exclusive_minimum, exclusive_maximum, min_length):
            limits = {
                "minimum": minimum,
                "exclusive_minimum": exclusive_minimum,
                "exclusive_maximum": exclusive_maximum,
                "min_length": min_length,
            }
            args = "".join(f", {name}={value!r}" for name, value in limits.items() if value is not None)
            return f"_limit(_{kind}{args})"
        case Const(value):
            return f"_const({value!r})"
        case Enum(values, _):
            return f"_enum({values!r})"
        case Free():
            return "_free"
        case Array(item):
            return f"_array({parser(item, names)})"
        case Ref(name):
            return names.decoder(name) if name in names.unions else f"{names.type(name)}.from_json"
        case _:
            return f"_{type_}"


def declaration(f: Field, names: Names) -> str:
    name = field_name(f.name)
    return f"    {name}: {annotation(f.type, names)}" if f.required else f"    {name}: {annotation(f.type, names)} | None = None"


def write(f: Field) -> str:
    attribute = f"self.{field_name(f.name)}"
    put = f"_put_number(out, {f.name!r}, {attribute})" if is_number(f.type) else f"out[{f.name!r}] = _dump({attribute})"
    if f.required:
        return f"        {put}"
    return (
        f"        if {attribute} is not None:\n            {put}\n"
        f"        else:\n            out.pop({f.name!r}, None)"
    )


def read(f: Field, names: Names) -> str:
    parse = parser(f.type, names)
    if not f.tolerant:
        return parse
    assert isinstance(f.type, Ref)
    return f"_tolerant({parse}, lambda value: {names.type(f.type.name)}(raw=_free(value)))"


def emit_object(obj: Object, names: Names = Names()) -> str:
    name = names.type(obj.name)
    typed = sorted(obj.typed, key=lambda f: not f.required)
    fields = "\n".join(declaration(f, names) for f in typed)
    checks = "".join(f"        _required(obj, {f.name!r}, {parser(f.type, names)})\n" for f in obj.consts)
    if obj.exactly_one:
        checks += f"        _exactly_one(obj, {obj.exactly_one!r})\n"
    reads = ", ".join(
        [
            f"{field_name(f.name)}={'_required' if f.required else '_optional'}(obj, {f.name!r}, {read(f, names)})"
            for f in typed
        ]
        + ["raw=copy.deepcopy(obj)"]
    )
    writes = "\n".join([write(f) for f in typed] + [f"        out[{f.name!r}] = {f.type.value!r}" for f in obj.consts])
    return f"""
@dataclass(frozen=True)
class {name}:
{fields}
    raw: Mapping[str, Any] = field(default_factory=dict[str, Any], compare=False, repr=False)

    @staticmethod
    def from_json(value: Any) -> {name}:
        obj = _object(value)
{checks}        return {name}({reads})

    def to_json(self) -> dict[str, Any]:
        out = copy.deepcopy(dict(self.raw))
{writes}
        return out
"""


def predicate(variant: Variant, selectors: tuple[str, ...]) -> str:
    match variant.match:
        case Tag(value):
            return f"_tag({value!r})"
        case Key(name):
            return f"_key({name!r}, {selectors!r})"
        case Always():
            return "_always"


def emit_union(union: Union, names: Names) -> str:
    name = names.type(union.name)
    decode = names.decoder(union.name)
    table = f"_{union.name.upper()}_VARIANTS"
    cases = "\n".join(f"    ({predicate(v, union.selectors)}, {names.type(v.name)}.from_json)," for v in union.variants)
    members = [names.type(v.name) for v in union.variants]
    if not union.open:
        return f"""
{table}: _Variants = [
{cases}
]

{name} = {" | ".join(members)}


def {decode}(value: Any) -> {name}:
    return _dispatch(value, {table})
"""
    unknown = f"{names.prefix(union.name)}Unknown{union.name}"
    return f"""
@dataclass(frozen=True)
class {unknown}:
    raw: Mapping[str, Any]

    def to_json(self) -> dict[str, Any]:
        return copy.deepcopy(dict(self.raw))


{table}: _Variants = [
{cases}
]

{name} = {" | ".join(members + [unknown])}


def {decode}(value: Any) -> {name}:
    if not _within(value, _MAX_DEPTH):
        return {unknown}({{}})
    try:
        if not _unicode(value):
            raise ValueError("a string holds a lone surrogate")
        return _dispatch(value, {table})
    except ValueError:
        return {unknown}(copy.deepcopy(cast(dict[str, Any], value)) if isinstance(value, dict) else {{}})
"""
