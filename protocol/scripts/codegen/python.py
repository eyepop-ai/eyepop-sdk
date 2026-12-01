import keyword
from dataclasses import dataclass

from .model import runtime, length_code, Always, Array, Const, Constrained, Enum, Field, Free, Key, Model, Naming, Object, Ref, Tag, Type, Union, Variant, Wire, is_number, snake

HEADER = '# Generated from protocol/schema by protocol/scripts/generate.py. Do not edit.\n' + runtime("runtime.py")

PY_TYPES = {"string": "str", "integer": "int", "number": "float", "boolean": "bool"}
LENGTHS = {"code point": "len"}


def field_name(name: str) -> str:
    name = snake(name)
    return name + "_" if keyword.iskeyword(name) else name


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
