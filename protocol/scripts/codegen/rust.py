from .model import runtime, length_code, Always, Array, Const, Constrained, Enum, Field, Free, Key, Model, Naming, Object, Ref, Tag, Type, Union, Variant, Wire, is_number, snake, value_name

HEADER = '// Generated from protocol/schema by protocol/scripts/generate.py. Do not edit.\n' + runtime("runtime.rs")

KEYWORDS = {
    *("as", "break", "const", "continue", "else", "enum", "extern", "false", "fn", "for", "if", "impl", "in", "let", "loop"),
    *("match", "mod", "move", "mut", "pub", "ref", "return", "static", "struct", "trait", "true", "type", "unsafe", "use"),
    *("where", "while", "async", "await", "dyn"),
    *("abstract", "become", "box", "do", "final", "gen", "macro", "override", "priv", "try", "typeof", "unsized", "virtual", "yield"),
}
NOT_RAW = {"crate", "self", "Self", "super"}
RUST_TYPES = {"string": "String", "integer": "i64", "number": "f64", "boolean": "bool"}
PARSERS = {"string": "parse_string", "integer": "parse_integer", "number": "parse_number", "boolean": "parse_boolean"}
LENGTHS = {"code point": "text.chars().count() as f64"}


def emit(model: Model) -> str:
    def access(name: str) -> str:
        return "pub" if model.is_public(name) else "pub(crate)"

    tolerated = {f.type.name for o in model.objects for f in o.typed if f.tolerant}
    parts = [emit_enum(e, access(e.name)) for e in model.enums]
    parts += [emit_object(o, access(o.name), o.name in tolerated, o.name in model.built) for o in model.objects]
    parts += [emit_union(u, access(u.name)) for u in model.unions]
    return HEADER + "\n" + constants(model.wire) + "\n".join(parts)


def constants(wire: Wire) -> str:
    return (
        f"const INTEGER_MINIMUM: i128 = {wire.integer_minimum};\nconst INTEGER_MAXIMUM: i128 = {wire.integer_maximum};\n"
        f"const MAX_DEPTH: usize = {wire.max_depth};\n\npub(crate) fn length(text: &String) -> f64 {{\n    {length_code(LENGTHS, wire)}\n}}\n"
    )


def field_name(name: str) -> str:
    if name in NOT_RAW:
        return name + "_"
    return f"r#{name}" if name in KEYWORDS else name


def member(wire: str) -> str:
    return field_name(snake(wire))


FEATURES = frozenset(
    {"tolerant", "visibility", "integer", "number", "length", "exactly one", "depth", "duplicate keys", "unicode"}
)
NAMING = Naming(
    field=lambda owner, name: member(name), reserved=lambda field, fields: {"raw"}, value=lambda value: field_name(value_name(value))
)


def rust_type(type_: Type) -> str:
    match type_:
        case Constrained(kind):
            return RUST_TYPES[kind]
        case Enum(_, name):
            return name
        case Free():
            return "Map<String, Value>"
        case Array(item):
            return f"Vec<{rust_type(item)}>"
        case Ref(name):
            return name
        case _:
            return RUST_TYPES[type_]


def bound(value: float | None) -> str:
    return "None" if value is None else f"Some({float(value)!r})"


def parser(type_: Type) -> str:
    match type_:
        case Constrained(kind, minimum, exclusive_minimum, exclusive_maximum, min_length):
            measure = "length" if kind == "string" else "|n| *n as f64"
            low = float(min_length) if min_length is not None else minimum
            return f"limit({PARSERS[kind]}, {measure}, {bound(low)}, {bound(exclusive_minimum)}, {bound(exclusive_maximum)})"
        case Const(value):
            return f"parse_const({value!r})".replace("'", '"')
        case Enum(_, name):
            return f"{name}::from_json"
        case Free():
            return "parse_free"
        case Array(item):
            return f"parse_array({parser(item)})"
        case Ref(name):
            return f"{name}::from_json"
        case _:
            return PARSERS[type_]


def dump(type_: Type, ref: str) -> str:
    match type_:
        case Constrained(kind):
            return dump(kind, ref)
        case Enum() | Ref():
            return f"{ref}.to_json()"
        case Free():
            return f"Value::Object({ref}.clone())"
        case Array(item):
            return f"Value::Array({ref}.iter().map(|x| {dump(item, 'x')}).collect())"
        case "string":
            return f"Value::String({ref}.clone())"
        case "integer":
            return f"Value::from(*{ref})"
        case "number":
            return f"number_to_json(*{ref})"
        case _:
            return f"Value::Bool(*{ref})"


def emit_enum(enum: Enum, access: str) -> str:
    names = [field_name(n) for n in enum.value_names]
    variants = "\n".join(f"    {n}," for n in names)
    reads = "\n".join(f'            Some("{v}") => Ok({enum.name}::{n}),' for v, n in zip(enum.values, names, strict=True))
    writes = "\n".join(f'            {enum.name}::{n} => Value::from("{v}"),' for v, n in zip(enum.values, names, strict=True))
    return f"""
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
{access} enum {enum.name} {{
{variants}
}}

impl {enum.name} {{
    pub fn from_json(value: &Value) -> std::result::Result<{enum.name}, DecodeError> {{
        match value.as_str() {{
{reads}
            _ => fail(format!("unexpected value {{value}}")),
        }}
    }}

    pub fn to_json(&self) -> Value {{
        match self {{
{writes}
        }}
    }}
}}
"""


def constructor(obj: Object) -> str:
    parameters = ", ".join(f"{member(f.name)}: {rust_type(f.type)}" for f in obj.typed if f.required)
    values = "".join(f"            {member(f.name)}{'' if f.required else ': None'},\n" for f in obj.typed)
    return f"""    pub fn new({parameters}) -> {obj.name} {{
        {obj.name} {{
{values}            raw: Map::new(),
        }}
    }}

"""


def emit_object(obj: Object, access: str, tolerated: bool, built: bool) -> str:
    # A default would fill a required member with a value nobody chose, so a type that has one gets a constructor instead.
    needs_values = any(f.required for f in obj.typed)
    default = tolerated or (built and not needs_values)
    new = constructor(obj) if built and needs_values else ""
    fields = "\n".join(
        f"    pub {member(f.name)}: {rust_type(f.type) if f.required else f'Option<{rust_type(f.type)}>'},"
        for f in obj.typed
    )
    checks = "".join(f'        required(obj, "{f.name}", {parser(f.type)})?;\n' for f in obj.consts)
    if obj.exactly_one:
        keys = ", ".join(f'"{k}"' for k in obj.exactly_one)
        checks += f"        exactly_one(obj, &[{keys}])?;\n"
    reads = "\n".join(
        f'            {member(f.name)}: {"required" if f.required else "optional"}(obj, "{f.name}", {read(f)})?,' for f in obj.typed
    )
    writes = []
    for f in obj.typed:
        name = f"self.{member(f.name)}"
        if f.required:
            if is_number(f.type):
                writes.append(f'        put_number(&mut out, "{f.name}", {name});')
            else:
                writes.append(f'        out.insert("{f.name}".to_string(), {dump(f.type, f"(&{name})")});')
        else:
            put = (
                f'put_number(&mut out, "{f.name}", *x);'
                if is_number(f.type)
                else f'out.insert("{f.name}".to_string(), {dump(f.type, "x")});'
            )
            writes.append(
                f'        if let Some(x) = &{name} {{\n            {put}\n        }} else {{\n            out.remove("{f.name}");\n        }}'
            )
    writes += [f'        out.insert("{f.name}".to_string(), Value::from("{f.type.value}"));' for f in obj.consts]
    return f"""
#[derive(Debug, Clone, PartialEq{", Default" if default else ""})]
{access} struct {obj.name} {{
{fields}
    pub raw: Map<String, Value>,
}}

impl {obj.name} {{
{new}    pub fn from_json(value: &Value) -> std::result::Result<{obj.name}, DecodeError> {{
        let obj = parse_object(value)?;
{checks}        Ok({obj.name} {{
{reads}
            raw: obj.clone(),
        }})
    }}

    pub fn to_json(&self) -> Value {{
        let mut out = self.raw.clone();
{chr(10).join(writes)}
        Value::Object(out)
    }}
}}
"""


def read(f: Field) -> str:
    if not f.tolerant:
        return parser(f.type)
    name = f.type.name
    return f"tolerant({parser(f.type)}, |value| Ok({name} {{ raw: parse_object(value)?.clone(), ..Default::default() }}))"


def condition(variant: Variant) -> str | None:
    match variant.match:
        case Tag(value):
            return f'obj.get("type").and_then(Value::as_str) == Some("{value}")'
        case Key(name):
            return f'obj.contains_key("{name}")'
        case Always():
            return None


def emit_union(union: Union, access: str) -> str:
    name = union.name
    members = "\n".join(f"    {v.name}({v.name})," for v in union.variants)
    if union.open:
        members += "\n    Unknown(Map<String, Value>),"
    arms = []
    for v in union.variants:
        branch = f"{name}::{v.name}({v.name}::from_json(value)?)"
        cond = condition(v)
        check = ""
        if isinstance(v.match, Key):
            keys = ", ".join(f'"{k}"' for k in union.selectors)
            check = f"            exactly_one(obj, &[{keys}])?;\n"
        arms.append(f"        if {cond} {{\n{check}            return Ok({branch});\n        }}" if cond else f"        return Ok({branch});")
    if not any(condition(v) is None for v in union.variants):
        arms.append('        fail("no variant matches".to_string())')
    dumps = "\n".join(f"            {name}::{v.name}(v) => v.to_json()," for v in union.variants)
    decode = ""
    if union.open:
        dumps += f"\n            {name}::Unknown(raw) => Value::Object(raw.clone()),"
        decode = f"""
    pub fn decode(value: &Value) -> {name} {{
        if !within(value, MAX_DEPTH) {{
            return {name}::Unknown(Map::new());
        }}
        {name}::from_json(value)
            .unwrap_or_else(|_| {name}::Unknown(value.as_object().cloned().unwrap_or_default()))
    }}
"""
    return f"""
#[derive(Debug, Clone, PartialEq)]
{access} enum {name} {{
{members}
}}

impl {name} {{
    pub fn from_json(value: &Value) -> std::result::Result<{name}, DecodeError> {{
        let obj = parse_object(value)?;
{chr(10).join(arms)}
    }}
{decode}
    pub fn to_json(&self) -> Value {{
        match self {{
{dumps}
        }}
    }}
}}
"""
