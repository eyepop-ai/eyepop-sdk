import re
from collections.abc import Callable, Collection, Mapping, Sequence
from dataclasses import dataclass
from functools import cached_property
from pathlib import Path
from typing import NoReturn


class SchemaError(ValueError):
    """A schema the generator refuses. `kind` names the rule broken and `location` the schema pointer, so callers need not read the message."""

    def __init__(self, kind: str, message: str, location: str = ""):
        super().__init__(f"{location}: {message}" if location else message)
        self.kind = kind
        self.location = location


@dataclass(frozen=True)
class Const:
    value: str


@dataclass(frozen=True)
class Enum:
    values: tuple[str, ...]
    name: str
    doc: str | None = None
    value_docs: tuple[str, ...] = ()

    @property
    def value_names(self) -> tuple[str, ...]:
        return tuple(value_name(v) for v in self.values)


def value_name(value: str) -> str:
    return "".join(part[:1].upper() + part[1:] for part in re.split(r"[^0-9A-Za-z]+", value) if part)


@dataclass(frozen=True)
class Free:
    pass


@dataclass(frozen=True)
class Array:
    item: "Type"


@dataclass(frozen=True)
class Ref:
    name: str


@dataclass(frozen=True)
class Constrained:
    kind: str
    minimum: float | None = None
    exclusive_minimum: float | None = None
    exclusive_maximum: float | None = None
    min_length: int | None = None


Type = str | Constrained | Const | Enum | Free | Array | Ref


# The union of everything a client sends.
SENT = "Command"


def held(type_: Type) -> tuple[str, ...]:
    """The object or union a value of this type holds, if any."""
    match type_:
        case Ref(name):
            return (name,)
        case Array(item):
            return held(item)
        case _:
            return ()


def is_number(type_: Type) -> bool:
    return type_ == "number" or (isinstance(type_, Constrained) and type_.kind == "number")


@dataclass(frozen=True)
class Field:
    name: str
    type: Type
    required: bool
    excluded: str | None = None
    # Set by `x-tolerant` on a `$ref` to an object with no required member: a value that cannot be read leaves that object
    # empty with only its raw JSON, so one bad nested value does not fail the whole message.
    tolerant: bool = False
    doc: str | None = None


@dataclass(frozen=True)
class Object:
    name: str
    fields: tuple[Field, ...]
    exactly_one: tuple[str, ...] = ()
    closed: bool = False
    doc: str | None = None

    @property
    def consts(self) -> tuple[Field, ...]:
        return tuple(f for f in self.fields if isinstance(f.type, Const))

    @property
    def typed(self) -> tuple[Field, ...]:
        return tuple(f for f in self.fields if not isinstance(f.type, Const))


@dataclass(frozen=True)
class Tag:
    value: str


@dataclass(frozen=True)
class Key:
    name: str


@dataclass(frozen=True)
class Always:
    pass


Match = Tag | Key | Always


@dataclass(frozen=True)
class Variant:
    name: str
    match: Match


@dataclass(frozen=True)
class Union:
    name: str
    variants: tuple[Variant, ...]
    open: bool
    selectors: tuple[str, ...]
    doc: str | None = None


@dataclass(frozen=True)
class Wire:
    integer_minimum: int
    integer_maximum: int
    length_unit: str
    max_depth: int

    @property
    def integer_digits(self) -> int:
        return max(len(str(abs(self.integer_minimum))), len(str(abs(self.integer_maximum))))


def runtime(filename: str) -> str:
    """The target-language support code an emitter writes ahead of the generated types, kept as a real file for its own tooling."""
    return (Path(__file__).parent / "runtime" / filename).read_text(encoding="utf-8")


def length_code(lengths: Mapping[str, str], wire: Wire) -> str:
    """The target-language expression an emitter keeps for the wire's length unit."""
    if wire.length_unit not in lengths:
        raise SchemaError("unsupported_length_unit", f"the length unit {wire.length_unit!r} has no implementation; known: {', '.join(lengths)}")
    return lengths[wire.length_unit]


WIRE = Wire(integer_minimum=-(2**63), integer_maximum=2**63 - 1, length_unit="code point", max_depth=64)

WIRE_RULES = {
    "integer": (
        f"An integer is a JSON number whose exact decimal value is whole and lies from {WIRE.integer_minimum} to {WIRE.integer_maximum}"
        " (int64), however the token is written (1.0, 1e3 and 10e-1 are integers; 1.5, 1.00000000000000001 and 1e-1000000 are not)."
        " A decoder that reads the token as text normalises it to a sign, significant digits without leading or trailing zeros"
        " and a base-ten exponent; it rejects a negative exponent, more digits plus exponent than the bounds have digits,"
        " or a value outside the bounds. A decoder that reads a binary double checks that double's exact value the same way."
    ),
    "number": "A number is a JSON number whose value as a double is finite; one that overflows a double (1e400) is rejected.",
    "length": f"`minLength` counts Unicode {WIRE.length_unit}s: a character outside the Basic Multilingual Plane counts once.",
    "exactly one": "Exactly one of the listed keys is present in the object; a key whose value is null counts as present.",
    "depth": (
        f"A value nests at most {WIRE.max_depth} levels: an object or array is one level deeper than the value holding it,"
        " and the message object is level 1. A union decoder handed a deeper value returns Unknown with no fields and does"
        " not read below that level."
    ),
    "duplicate keys": "When an object repeats a key, the last value wins.",
    "unicode": "A string or key is valid Unicode: one holding a lone surrogate makes a union decoder return Unknown keeping every field.",
}


@dataclass(frozen=True)
class Model:
    objects: tuple[Object, ...]
    unions: tuple[Union, ...]
    wire: Wire = WIRE
    # Type names callers may see; None means the schemas set no visibility and every type is public.
    # Each emitter turns "not public" into its own language's marker.
    public: frozenset[str] | None = None

    def is_public(self, name: str) -> bool:
        return self.public is None or name in self.public

    @cached_property
    def built(self) -> frozenset[str]:
        """The types a caller builds: the public ones a command can hold. Any other public type is only ever read."""
        parts = {o.name: {name for f in o.fields for name in held(f.type)} for o in self.objects}
        parts |= {u.name: {v.name for v in u.variants} for u in self.unions}

        def reached(names: frozenset[str]) -> frozenset[str]:
            wider = names.union(*(parts.get(name, ()) for name in names))
            return names if wider == names else reached(wider)

        return frozenset(name for name in reached(frozenset({SENT})) if self.is_public(name))

    @property
    def enums(self) -> tuple[Enum, ...]:
        found: list[Enum] = []

        def walk(type_: Type) -> None:
            if isinstance(type_, Enum):
                found.append(type_)
            elif isinstance(type_, Array):
                walk(type_.item)

        for obj in self.objects:
            for f in obj.fields:
                walk(f.type)
        return tuple(sorted(found, key=lambda e: e.name))

    @property
    def features(self) -> frozenset[str]:
        """What an emitter must implement to generate these schemas: `tolerant` and `visibility` when they are in use, and every wire rule."""
        used = {*WIRE_RULES}
        if any(f.tolerant for obj in self.objects for f in obj.fields):
            used.add("tolerant")
        if self.public is not None:
            used.add("visibility")
        return frozenset(used)

    def unions_of(self, obj: Object) -> list[str]:
        return [u.name for u in self.unions if any(v.name == obj.name for v in u.variants)]


IDENTIFIER = re.compile(r"[A-Za-z][A-Za-z0-9_]*")


@dataclass(frozen=True)
class Naming:
    field: Callable[[str, str], str]
    reserved: Callable[[Field, Sequence[Field]], Collection[str]]
    value: Callable[[str], str] | None = None
    values: frozenset[str] = frozenset()


def check_fields(owner: str, where: str, fields: Sequence[Field], places: Mapping[str, str], namings: Mapping[str, Naming]) -> None:
    for f in fields:
        if not IDENTIFIER.fullmatch(f.name):
            raise SchemaError("property_not_identifier", f"property {f.name!r} of {owner} is not an identifier ([A-Za-z][A-Za-z0-9_]*)", places[f.name])
    for language, naming in namings.items():
        taken: dict[str, str] = {}
        for f in fields:
            name = naming.field(owner, f.name)
            if name in naming.reserved(f, fields):
                raise SchemaError("property_reserved", f"property {f.name!r} of {owner} becomes the {language} name {name}, which the generated code already uses", places[f.name])
            if name in taken:
                raise SchemaError("property_collision", f"properties {taken[name]!r} and {f.name!r} of {owner} both become the {language} name {name}", where)
            taken[name] = f.name


def check_literal(where: str, what: str, text: str) -> None:
    if not text.isprintable() or any(c in text for c in "\\\"'"):
        raise SchemaError("bad_literal", f"{what} holds a quote, a backslash or a character that is not printable, which a generated string literal cannot hold", where)


def check_values(enum: Enum, where: str, namings: Mapping[str, Naming]) -> None:
    for v in enum.values:
        check_literal(where, f"enum value {v!r} of {enum.name}", v)
        if not IDENTIFIER.fullmatch(value_name(v)):
            raise SchemaError("enum_value_not_identifier", f"enum value {v!r} of {enum.name} does not start with a letter, so it has no identifier", where)
    for language, naming in namings.items():
        if naming.value is None:
            continue
        taken: dict[str, str] = {}
        for v in enum.values:
            name = naming.value(v)
            if name in naming.values:
                raise SchemaError("enum_value_reserved", f"enum value {v!r} of {enum.name} becomes the {language} name {name}, which the generated code already uses", where)
            if name in taken:
                raise SchemaError("enum_value_collision", f"enum values {taken[name]!r} and {v!r} of {enum.name} both become the {language} name {name}", where)
            taken[name] = v


def pascal(name: str) -> str:
    return name[:1].upper() + name[1:]


def words(name: str) -> list[str]:
    """Lowercase words of a wire name, which may be camelCase or snake_case: worldX and world_x give [world, x].

    Digits stay on their word (k1, ipv4) and a plural acronym stays whole (assetIDs gives [asset, ids]).
    """
    return [w.lower() for w in re.findall(r"[A-Z]+s(?![a-z])|[A-Z]+[0-9]*(?![a-z])|[A-Z]?[a-z]+[0-9]*|[0-9]+", name)]


def snake(name: str) -> str:
    return "_".join(words(name))


def singular(name: str) -> str:
    return name.removesuffix("s")


def ref_name(node: dict) -> str:
    return node["$ref"].removesuffix(".json")


NUMBER_LIMITS = ("minimum", "exclusiveMinimum", "exclusiveMaximum")
LIMITS = (*NUMBER_LIMITS, "minLength")
SCALARS = {"string": ("minLength",), "integer": NUMBER_LIMITS, "number": NUMBER_LIMITS, "boolean": ()}
ANNOTATIONS = ("$schema", "$id", "title", "description", "$comment", "examples", "deprecated", "default", "readOnly", "writeOnly")
IGNORED = {
    "additionalProperties": (
        "true or false",
        "decoders are tolerant readers: they accept and keep fields the schema does not name; `false` is read only to check union dispatch",
    ),
    "not": (
        '{"const": <string>} on a string',
        "a union tries its open-`type` variant last, and the model checks that it excludes every tagged sibling; a decoder does not check it",
    ),
}


def selector(body: dict) -> tuple[str, ...]:
    entries = body.get("oneOf", ())
    keys = [e["required"][0] for e in entries if set(e) == {"required"} and len(e["required"]) == 1]
    return tuple(keys) if entries and len(keys) == len(entries) else ()


def kind(body: dict) -> str:
    if "properties" in body:
        return "object"
    if "oneOf" in body:
        return "union"
    return "scalar"


def refs(schemas: Mapping[str, dict], node: object) -> list[str]:
    if isinstance(node, list):
        return [name for item in node for name in refs(schemas, item)]
    if not isinstance(node, dict):
        return []
    own = node.get("$ref")
    found = [own.removesuffix(".json")] if isinstance(own, str) and isinstance(schemas.get(own.removesuffix(".json")), dict) else []
    return found + [name for key, item in node.items() if key != "$ref" for name in refs(schemas, item)]


def bases(schemas: Mapping[str, dict], body: dict) -> list[str]:
    return refs(schemas, [part for part in body.get("allOf", ()) if isinstance(part, dict) and set(part) == {"$ref"}])


def required_names(schemas: Mapping[str, dict], body: dict) -> set[str]:
    # The `oneOf` entries are one-key `required` selectors, which make a key required as well.
    own = set(body.get("required", ())) | {key for entry in body.get("oneOf", ()) for key in entry.get("required", ())}
    return own.union(*(required_names(schemas, schemas[base]) for base in bases(schemas, body)))


def property_names(schemas: Mapping[str, dict], body: dict) -> set[str]:
    return set(body.get("properties", {})).union(*(property_names(schemas, schemas[base]) for base in bases(schemas, body)))


def check(schemas: Mapping[str, dict], name: str) -> None:
    def fail(path: list[str], kind: str, message: str) -> NoReturn:
        raise SchemaError(kind, message, f"{name}.json#{''.join('/' + p for p in path)}")

    def ignored(node: dict, key: str) -> bool:
        if key == "additionalProperties":
            return isinstance(node[key], bool)
        if key == "not":
            excluded = node[key]
            return node.get("type") == "string" and isinstance(excluded, dict) and set(excluded) == {"const"} and isinstance(excluded["const"], str)
        return False

    def allow(node: dict, path: list[str], keywords: set[str]) -> None:
        for key in node:
            if key in keywords or key in ANNOTATIONS or (key in IGNORED and ignored(node, key)):
                continue
            if key in IGNORED:
                fail(path, "restricted_keyword", f"`{key}` is only accepted as {IGNORED[key][0]}")
            fail(path, "unsupported_keyword", f"`{key}` is not supported here")

    def a_schema(node: object, path: list[str]) -> None:
        if not isinstance(node, dict):
            fail(path, "not_a_schema", f"a schema here must be an object, not {node!r}")

    def acyclic(start: str, path: list[str], kind: str, keyword: str, via: Callable[[str], list[str]], seen: tuple[str, ...] = ()) -> None:
        if start in seen:
            fail(path, kind, f"`{keyword}` cycle: {' -> '.join(seen + (start,))}")
        for following in via(start):
            acyclic(following, path, kind, keyword, via, seen + (start,))

    def target(node: object, path: list[str]) -> dict:
        a_schema(node, path)
        allow(node, path, {"$ref", "x-tolerant"})
        ref = node.get("$ref")
        if not isinstance(ref, str) or not ref.endswith(".json") or not isinstance(schemas.get(ref_name(node)), dict):
            fail(path, "bad_ref", f"`$ref` {ref!r} does not name a schema file")
        return schemas[ref_name(node)]

    def object_(node: object, path: list[str]) -> None:
        a_schema(node, path)
        allow(node, path, {"type", "properties", "required", "allOf", "oneOf"})
        if node.get("type", "object") != "object":
            fail(path, "bad_object_type", "`type` beside `properties` must be 'object'")
        if not isinstance(node["properties"], dict):
            fail(path + ["properties"], "bad_properties", "`properties` must be an object")
        for i, part in enumerate(node.get("allOf", ())):
            if kind(target(part, path + ["allOf", str(i)])) != "object":
                fail(path + ["allOf", str(i)], "bad_all_of", "`allOf` must reference an object schema")
        for base in bases(schemas, node):
            acyclic(base, path + ["allOf"], "all_of_cycle", "allOf", lambda n: bases(schemas, schemas[n]))
        for i, entry in enumerate(node.get("oneOf", ())):
            if not isinstance(entry, dict) or set(entry) != {"required"} or len(entry["required"]) != 1:
                fail(path + ["oneOf", str(i)], "bad_one_of", "`oneOf` beside `properties` must list one `required` key per entry")
        required = set(node.get("required", ())) | {entry["required"][0] for entry in node.get("oneOf", ())}
        missing = sorted(required - property_names(schemas, node))
        if missing:
            fail(path, "unknown_required", f"`required` names {', '.join(missing)}, which is not a property")
        for key, prop in node["properties"].items():
            value(prop, path + ["properties", key])

    def value(node: object, path: list[str]) -> None:
        a_schema(node, path)
        if "$ref" in node:
            if "x-tolerant" in node:
                tolerated = target(node, path)
                if node["x-tolerant"] is not True or kind(tolerated) != "object":
                    fail(path, "bad_tolerant", "`x-tolerant` must be true and beside a `$ref` to an object schema")
                if required_names(schemas, tolerated):
                    fail(path, "tolerant_required", "`x-tolerant` needs an object with no required member, because the fallback is that object built empty")
            if kind(target(node, path)) == "scalar":
                acyclic(ref_name(node), path, "ref_cycle", "$ref", lambda n: [r for r in refs(schemas, schemas[n]) if kind(schemas[r]) == "scalar"])
        elif "const" in node:
            allow(node, path, {"const", "type"})
            if not isinstance(node["const"], str) or node.get("type", "string") != "string":
                fail(path, "bad_const", "`const` must be a string")
        elif "enum" in node:
            allow(node, path, {"enum", "type", "x-valueDescriptions"})
            described = node.get("x-valueDescriptions")
            if described is not None and (not isinstance(described, dict) or set(described) != set(node["enum"]) or not all(isinstance(d, str) for d in described.values())):
                fail(path, "bad_value_descriptions", "`x-valueDescriptions` must map every `enum` value to a string")
            if not node["enum"] or not all(isinstance(v, str) for v in node["enum"]) or node.get("type", "string") != "string":
                fail(path, "bad_enum", "`enum` must list one or more strings")
        elif node.get("type") == "array":
            allow(node, path, {"type", "items"})
            if "items" not in node:
                fail(path, "missing_items", "an array needs `items`")
            value(node["items"], path + ["items"])
        elif node.get("type") == "object" and "properties" in node:
            object_(node, path)
        elif node.get("type") == "object":
            allow(node, path, {"type"})
        elif isinstance(node.get("type"), str) and node["type"] in SCALARS:
            allow(node, path, {"type", *SCALARS[node["type"]]})
        elif "properties" in node and "type" not in node:
            fail(path, "missing_object_type", "an object with `properties` needs `\"type\": \"object\"`")
        else:
            if "type" not in node:
                allow(node, path, set())
            fail(path, "bad_type", f"`type` must be one of object, array, {', '.join(SCALARS)}, not {node.get('type')!r}")

    def union(node: dict, path: list[str]) -> None:
        allow(node, path, {"oneOf"})
        for i, item in enumerate(node["oneOf"]):
            at = path + ["oneOf", str(i)]
            a_schema(item, at)
            if "$ref" in item:
                if kind(target(item, at)) != "object":
                    fail(at, "variant_not_object", "a union variant must reference an object schema")
            elif "properties" in item:
                object_(item, at)
                if not item["properties"].get("type", {}).get("const") and not item.get("required"):
                    fail(at, "unnamed_variant", "an inline union variant needs a `type` const or a `required` key to name it")
            else:
                fail(at, "bad_variant", "a union variant must be a `$ref` or an object with `properties`")

    body = schemas[name]
    a_schema(body, [])
    {"object": object_, "union": union, "scalar": value}[kind(body)](body, [])


def public_types(objects: Mapping[str, Object], unions: Sequence[Union], sources: Mapping[str, str], listed: Sequence[str]) -> frozenset[str]:
    """Every type defined in a listed schema file: the file's own type, its inline variants and the enums it declares.

    Nothing is added for the caller, so a public type that holds or contains a type from an unlisted file fails here
    instead of leaking it.
    """
    public = frozenset(name for name, origin in sources.items() if origin.split(".json#")[0] in listed)
    for file in listed:
        if not any(origin.split(".json#")[0] == file for origin in sources.values()):
            raise SchemaError("public_no_type", f"the public list names {file!r}, which defines no type")

    for obj in objects.values():
        for name in (n for f in obj.fields for n in held(f.type)) if obj.name in public else ():
            if name not in public:
                raise SchemaError("public_holds_internal", f"public type {obj.name} holds {name}, which is not on the public list")
    for union in unions:
        for variant in union.variants if union.name in public else ():
            if variant.name not in public:
                raise SchemaError("public_variant_internal", f"public type {union.name} has the variant {variant.name}, which is not on the public list")
    return public


def flatten(schemas: Mapping[str, dict], body: dict, where: str) -> tuple[dict, set, tuple[str, ...], dict]:
    """An object's properties, required names, selector and property locations, with its `allOf` bases folded in."""
    properties: dict = {}
    required: set = set()
    places: dict = {}
    exactly_one = selector(body)
    for part in body.get("allOf", ()):
        base_properties, base_required, base_selector, base_places = flatten(schemas, schemas[ref_name(part)], f"{ref_name(part)}.json#")
        properties |= base_properties
        required |= base_required
        places |= base_places
        exactly_one = exactly_one or base_selector
    own = body.get("properties", {})
    places |= {key: f"{where}/properties/{key}" for key in own}
    return properties | own, required | set(body.get("required", ())), exactly_one, places


class Builder:
    """Collects the types found in the schemas. `origin` is the schema location a type is claimed from, passed down so a clash names it."""

    def __init__(self, schemas: Mapping[str, dict], namings: Mapping[str, Naming]):
        self.schemas = schemas
        self.namings = namings
        self.objects: dict[str, Object] = {}
        self.sources: dict[str, str] = {}

    def claim(self, name: str, origin: str) -> str:
        if name in self.sources:
            raise SchemaError("duplicate_type", f"two types are named {name}; the other comes from {self.sources[name]}", origin)
        self.sources[name] = origin
        return name

    def add_object(self, name: str, body: dict, where: str, origin: str) -> str:
        properties, required, exactly_one, places = flatten(self.schemas, body, where)
        fields = tuple(
            Field(key, self.type_of(prop, name + pascal(key), places[key], origin), key in required, prop.get("not", {}).get("const"), prop.get("x-tolerant") is True, prop.get("description") or self.schemas.get(prop.get("$ref", "").removesuffix(".json"), {}).get("description"))
            for key, prop in properties.items()
        )
        for f in fields:
            if isinstance(f.type, Const):
                check_literal(places[f.name], f"const property key {f.name!r} of {name}", f.name)
        check_fields(name, where, [f for f in fields if not isinstance(f.type, Const)], places, self.namings)
        self.objects[self.claim(name, origin)] = Object(name, fields, exactly_one, body.get("additionalProperties") is False, body.get("description"))
        return name

    def type_of(self, prop: dict, hint: str, where: str, origin: str) -> Type:
        if "$ref" in prop:
            target = self.schemas[ref_name(prop)]
            return self.type_of(target, hint, f"{ref_name(prop)}.json#", origin) if kind(target) == "scalar" else Ref(pascal(ref_name(prop)))
        if "const" in prop:
            check_literal(where, f"const value {prop['const']!r}", prop["const"])
            return Const(prop["const"])
        if "enum" in prop:
            descriptions = prop.get("x-valueDescriptions", {})
            enum = Enum(tuple(prop["enum"]), self.claim(hint, origin), prop.get("description"), tuple(descriptions.get(v) for v in prop["enum"]) if descriptions else ())
            check_values(enum, where, self.namings)
            return enum
        if prop["type"] == "array":
            return Array(self.type_of(prop["items"], singular(hint), f"{where}/items", origin))
        if prop["type"] == "object":
            return Ref(self.add_object(hint, prop, where, origin)) if "properties" in prop else Free()
        if any(key in prop for key in LIMITS):
            return Constrained(
                prop["type"], prop.get("minimum"), prop.get("exclusiveMinimum"), prop.get("exclusiveMaximum"), prop.get("minLength")
            )
        return prop["type"]

    def variant_names(self, name: str, body: dict) -> list[str]:
        names = []
        for i, item in enumerate(body["oneOf"]):
            origin = f"{name}.json#/oneOf/{i}"
            if "$ref" in item:
                names.append(pascal(ref_name(item)))
                continue
            type_name = pascal(name) + variant_suffix(item)
            if not IDENTIFIER.fullmatch(type_name):
                raise SchemaError("variant_name_not_identifier", f"the inline variant's type name {type_name} is not an identifier ([A-Za-z][A-Za-z0-9_]*)", origin)
            names.append(self.add_object(type_name, item, origin, origin))
        return names

    def union_of(self, name: str, body: dict, roots: Sequence[str]) -> Union:
        variants = variants_of(name, [self.objects[n] for n in self.variant_names(name, body)])
        return Union(pascal(name), variants, name in roots, tuple(v.match.name for v in variants if isinstance(v.match, Key)), body.get("description"))


def parse(
    schemas: Mapping[str, dict], roots: Sequence[str], namings: Mapping[str, Naming] | None = None, public: Sequence[str] | None = None
) -> Model:
    for name in schemas:
        check(schemas, name)
    if public is not None and not public:
        raise SchemaError("public_empty", "the public list is empty")
    for name in public or ():
        if name not in schemas:
            raise SchemaError("public_unknown", f"the public list names {name!r}, which is not a schema")
    builder = Builder(schemas, namings or {})
    for name, body in schemas.items():
        if kind(body) == "union":
            builder.claim(pascal(name), f"{name}.json#")
    for name, body in schemas.items():
        if kind(body) == "object":
            builder.add_object(pascal(name), body, f"{name}.json#", f"{name}.json#")
    unions = tuple(builder.union_of(name, body, roots) for name, body in schemas.items() if kind(body) == "union")
    missing = [root for root in roots if pascal(root) not in {u.name for u in unions}]
    if missing:
        raise SchemaError("root_not_union", f"requested roots that are not unions: {', '.join(missing)}")
    visible = None if public is None else public_types(builder.objects, unions, builder.sources, public)
    return Model(tuple(builder.objects.values()), unions, public=visible)


def variant_suffix(item: dict) -> str:
    tag = item.get("properties", {}).get("type", {}).get("const")
    return pascal(tag if tag else item["required"][0])


def tag_of(obj: Object) -> str | None:
    for f in obj.fields:
        if f.name == "type" and isinstance(f.type, Const):
            return f.type.value
    return None


def type_field(obj: Object) -> Field | None:
    return next((f for f in obj.fields if f.name == "type"), None)


def open_type(obj: Object) -> bool:
    return tag_of(obj) is None and type_field(obj) is not None


def accepts(field: Field, tag: str) -> bool:
    if isinstance(field.type, Enum):
        return tag in field.type.values
    return tag != field.excluded


def variants_of(name: str, objects: list[Object]) -> tuple[Variant, ...]:
    names = [o.name for o in objects]
    for i, obj in enumerate(objects):
        if obj.name in names[:i]:
            raise SchemaError("duplicate_variant", f"variant {obj.name} is listed twice", f"{name}.json#/oneOf/{i}")
    variants = [Variant(obj.name, match_of(f"{name}.json#/oneOf/{i}", obj, objects[:i], objects[:i] + objects[i + 1 :], objects)) for i, obj in enumerate(objects)]
    return tuple(sorted(variants, key=lambda v: isinstance(v.match, Always)))


def match_of(where: str, obj: Object, earlier: Sequence[Object], others: Sequence[Object], objects: Sequence[Object]) -> Match:
    """How a union decoder recognises `obj`: by its `type` const, by being the one open `type`, or by a key no other variant has."""
    tag = tag_of(obj)
    if tag is not None:
        twin = next((o for o in earlier if tag_of(o) == tag), None)
        if twin:
            raise SchemaError("duplicate_tag", f"variants {twin.name} and {obj.name} both have the `type` const {tag!r}", where)
        if not type_field(obj).required:
            raise SchemaError("tag_not_required", f"variant {obj.name} has the `type` const {tag!r} but does not require `type`", where)
        return Tag(tag)
    if open_type(obj):
        twin = next((o for o in earlier if open_type(o)), None)
        if twin:
            raise SchemaError("duplicate_open_type", f"variants {twin.name} and {obj.name} both have an open `type`", where)
        taken = next((o for o in others if tag_of(o) is not None and accepts(type_field(obj), tag_of(o))), None)
        if taken:
            raise SchemaError("open_type_accepts_tag", f"variant {obj.name} has an open `type` that accepts the `type` const {tag_of(taken)!r} of variant {taken.name}", where)
        return Always()
    holders = {f.name: o.name for o in reversed(others) for f in o.fields}
    required = sorted(f.name for f in obj.fields if f.required)
    own = [key for key in required if key not in holders]
    if not required:
        raise SchemaError("no_required_key", f"variant {obj.name} has no `type` const and no required key", where)
    if not own:
        taken = ", ".join(f"{key} (a property of {holders[key]})" for key in required)
        raise SchemaError("no_own_key", f"variant {obj.name} has no `type` const and no required key that is not a property of another variant: {taken}", where)
    unclosed = next((o for o in objects if not o.closed), None)
    if unclosed:
        raise SchemaError("unclosed_variant", f"variant {obj.name} is picked by its key {own[0]}, so every variant must set `additionalProperties: false`, and {unclosed.name} does not", where)
    return Key(own[0])
