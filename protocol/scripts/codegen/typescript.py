from .model import runtime, length_code, Always, Array, Const, Constrained, Enum, Field, Free, Key, Model, Naming, Object, Ref, Tag, Type, Union, Wire, is_number

HEADER = "// Generated from protocol/schema by protocol/scripts/generate.py. Do not edit.\n" + runtime("runtime.ts")

TS_TYPES = {"string": "string", "integer": "Integer", "number": "number", "boolean": "boolean"}
READERS = {"string": "readString", "integer": "readInteger", "number": "readNumber", "boolean": "readBoolean"}
LENGTHS = {"code point": "[...text].length"}
LIMIT_NAMES = (("minimum", "minimum"), ("exclusive_minimum", "exclusiveMinimum"), ("exclusive_maximum", "exclusiveMaximum"))

FEATURES = frozenset(
    {"tolerant", "visibility", "integer", "number", "length", "exactly one", "depth", "duplicate keys", "unicode"}
)
NAMING = Naming(field=lambda owner, name: name, reserved=lambda field, fields: {"raw"})


def literal(text: str) -> str:
    return f"'{text}'"


def constants(wire: Wire) -> str:
    return f"""
const INTEGER_MINIMUM = {wire.integer_minimum}n
const INTEGER_MAXIMUM = {wire.integer_maximum}n
const INTEGER_DIGITS = {wire.integer_digits}
const MAX_DEPTH = {wire.max_depth}

export function length(text: string): number {{
  return {length_code(LENGTHS, wire)}
}}
"""


def doc(text: str | None, indent: str = "") -> str:
    if not text:
        return ""
    lines = text.replace("*/", "*\\/").split("\n")
    if len(lines) == 1:
        return f"{indent}/** {lines[0]} */\n"
    return f"{indent}/**\n" + "".join(f"{indent} * {line}\n" for line in lines) + f"{indent} */\n"


def emit(model: Model) -> str:
    parts = [emit_enum(e, model.is_public(e.name)) for e in model.enums]
    parts += [emit_object(o, model.is_public(o.name), o.name in model.built) for o in model.objects]
    parts += [emit_union(u, model.is_public(u.name)) for u in model.unions]
    return HEADER + constants(model.wire) + public_names(model) + "\n" + "\n\n".join(part.strip("\n") for part in parts) + "\n"


def public_names(model: Model) -> str:
    names = {e.name for e in model.enums if model.is_public(e.name)}
    names |= {o.name for o in model.objects if model.is_public(o.name)}
    names |= {u.name for u in model.unions if model.is_public(u.name)}
    names |= {"Unknown" + u.name for u in model.unions if u.open and model.is_public(u.name)}
    listed = ", ".join(literal(name) for name in sorted(names))
    return f"""
// What a caller can name; the package entry point exports exactly these types.
export const publicNames: ReadonlySet<string> = new Set([{listed}])
"""


def annotation(type_: Type) -> str:
    match type_:
        case Constrained(kind):
            return TS_TYPES[kind]
        case Const(value):
            return literal(value)
        case Enum(_, name):
            return name
        case Free():
            return "JsonObject"
        case Array(item):
            return f"ReadonlyArray<{annotation(item)}>"
        case Ref(name):
            return name
        case _:
            return TS_TYPES[type_]


def reader(type_: Type) -> str:
    match type_:
        case Constrained("string", _, _, _, min_length):
            return f"limitString(readString, {min_length})" if min_length else "readString"
        case Constrained(kind) as limited:
            limits = ", ".join(
                f"{name}: {getattr(limited, field)!r}" for field, name in LIMIT_NAMES if getattr(limited, field) is not None
            )
            return f"limitNumeric({READERS[kind]}, {{ {limits} }})" if limits else READERS[kind]
        case Const(value):
            return f"literal({literal(value)})"
        case Enum(values, _):
            return f"oneOf([{', '.join(literal(v) for v in values)}])"
        case Free():
            return "readFree"
        case Array(item):
            return f"readArray({reader(item)})"
        case Ref(name):
            return f"decode{name}"
        case _:
            return READERS[type_]


def writer(type_: Type, expr: str) -> str:
    match type_:
        case Free():
            return f"copyObject({expr})"
        case Array(item):
            return f"{expr}.map((item) => {writer(item, 'item')})"
        case Ref(name):
            return f"encode{name}({expr})"
        case _:
            return expr


def read_field(f: Field) -> str:
    read = reader(f.type)
    if f.tolerant:
        assert isinstance(f.type, Ref)
        read = f"tolerant({read}, (raw) => ({{ raw }}) as {f.type.name})"
    return f"{'required' if f.required else 'optional'}(obj, {literal(f.name)}, {read})"


def write_field(f: Field) -> str:
    target = f"out[{literal(f.name)}]"
    attribute = f"value.{f.name}"
    put = f"putNumber(out, {literal(f.name)}, {attribute})" if is_number(f.type) else f"{target} = {writer(f.type, attribute)}"
    if f.required:
        return f"  {put}"
    return f"  if ({attribute} !== undefined) {{\n    {put}\n  }} else {{\n    delete {target}\n  }}"


def emit_enum(enum: Enum, public: bool) -> str:
    members = " | ".join(literal(v) for v in enum.values)
    return f"\n{doc(enum.doc) if public else ''}export type {enum.name} = {members}\n"


def emit_object(obj: Object, public: bool, built: bool) -> str:
    name = obj.name
    members = "".join(
        f"{doc(f.doc, '  ') if public else ''}  readonly {f.name}{'' if f.required else '?'}: {annotation(f.type)}\n" for f in obj.fields
    )
    selector = f"  exactlyOne(obj, [{', '.join(literal(k) for k in obj.exactly_one)}])\n" if obj.exactly_one else ""
    reads = "".join(f"    {f.name}: {read_field(f)},\n" for f in obj.fields)
    writes = "\n".join([write_field(f) for f in obj.typed] + [f"  out[{literal(f.name)}] = {literal(f.type.value)}" for f in obj.consts])
    absent = " Leave it out of a value you build." if built else ""
    return f"""
{doc(obj.doc) if public else ''}export interface {name} {{
{members}  /** The JSON object this value was read from. `encode{name}` starts from it, so members the typed fields do not name are kept.{absent} */
  readonly raw{"?" if built else ""}: JsonObject
}}

export function decode{name}(value: unknown): {name} {{
  const obj = readObject(value)
{selector}  return {{
{reads}    raw: copyObject(obj),
  }}
}}

export function encode{name}(value: {name}): JsonObject {{
  const out = copyObject(value.raw{" ?? {}" if built else ""})
{writes}
  return out
}}
"""


def matches(variant_match, selectors: tuple[str, ...]) -> str:
    match variant_match:
        case Tag(value):
            return f"tag({literal(value)})"
        case Key(name):
            return f"key({literal(name)}, [{', '.join(literal(s) for s in selectors)}])"
        case Always():
            return "always"


def encoding_branch(variant, union: Union, last: bool) -> str:
    call = f"return encode{variant.name}(value as {variant.name})"
    match variant.match:
        case Tag(value):
            condition = f"value.type === {literal(value)}"
        case Key(name):
            condition = f"{literal(name)} in value"
        case Always():
            condition = "value.type !== undefined"
    if last and not union.open:
        return f"  {call}\n"
    return f"  if ({condition}) {call}\n"


def emit_union(union: Union, public: bool) -> str:
    name = union.name
    members = [v.name for v in union.variants]
    table = f"{name[:1].lower() + name[1:]}Variants"
    cases = "".join(f"  [{matches(v.match, union.selectors)}, decode{v.name}],\n" for v in union.variants)
    branches = "".join(encoding_branch(v, union, i == len(members) - 1) for i, v in enumerate(union.variants))
    encode_end = "  return copyObject(value.raw)\n" if union.open else ""
    table_type = " | ".join(members)
    if not union.open:
        return f"""
{doc(union.doc) if public else ''}export type {name} = {table_type}

const {table}: Variants<{table_type}> = [
{cases}]

export function decode{name}(value: unknown): {name} {{
  return dispatch(value, {table})
}}

export function encode{name}(value: {name}): JsonObject {{
{branches}{encode_end}}}
"""
    unknown = f"Unknown{name}"
    return f"""
/** A {name} this SDK has no variant for, or one that does not match its schema. `raw` holds what the peer sent. */
export interface {unknown} {{
  readonly type?: undefined
  readonly raw: JsonObject
}}

{doc(union.doc) if public else ''}export type {name} = {table_type} | {unknown}

const {table}: Variants<{table_type}> = [
{cases}]

export function decode{name}(value: unknown): {name} {{
  if (!within(value, MAX_DEPTH)) return {{ raw: {{}} }}
  try {{
    if (!wellFormed(value)) throw new DecodeError('a string holds a lone surrogate')
    return dispatch(value, {table})
  }} catch (error) {{
    if (!(error instanceof DecodeError)) throw error
    return {{ raw: isObject(value) ? copyObject(value) : {{}} }}
  }}
}}

export function encode{name}(value: {name}): JsonObject {{
{branches}{encode_end}}}
"""
