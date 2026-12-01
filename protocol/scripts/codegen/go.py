from collections.abc import Callable

from .model import runtime, length_code, Always, Array, Const, Constrained, Enum, Free, Key, Model, Naming, Object, Ref, Tag, Type, Union, Variant, Wire, is_number, value_name, words

HEADER = '// Generated from protocol/schema by protocol/scripts/generate.py. Do not edit.\n' + runtime("runtime.go")

GO_TYPES = {"string": "string", "integer": "int64", "number": "float64", "boolean": "bool"}
PARSERS = {"string": "parseString", "integer": "parseInteger", "number": "parseNumber", "boolean": "parseBoolean"}
LENGTHS = {"code point": "len([]rune(text))"}


FEATURES = frozenset(
    {"tolerant", "visibility", "integer", "number", "length", "exactly one", "depth", "duplicate keys", "unicode"}
)
# Go writes initialisms in one case: TrackID, not TrackId. The list is golint's.
INITIALISMS = frozenset(
    {
        *("acl", "api", "ascii", "cpu", "css", "dns", "eof", "guid", "html", "http", "https", "id", "ip", "json", "lhs"),
        *("qps", "ram", "rhs", "rpc", "sla", "smtp", "sql", "ssh", "tcp", "tls", "ttl", "udp", "ui", "uid", "uuid"),
        *("uri", "url", "utf8", "vm", "xml", "xmpp", "xsrf", "xss"),
    }
)


def go_word(word: str) -> str:
    if word in INITIALISMS:
        return word.upper()
    if word.endswith("s") and word[:-1] in INITIALISMS:
        return word[:-1].upper() + "s"
    return word.capitalize()


def field_name(wire: str) -> str:
    return "".join(go_word(w) for w in words(wire))


NAMING = Naming(
    field=lambda owner, name: field_name(name),
    reserved=lambda field, fields: {"Raw", "ToJSON"},
    value=value_name,
    values=frozenset({"FromJSON"}),
)


def constants(wire: Wire) -> str:
    return f"""
const (
\tintegerMinimum = {wire.integer_minimum}
\tintegerMaximum = {wire.integer_maximum}
\tintegerDigits = {wire.integer_digits}
\tmaxDepth = {wire.max_depth}
)

func length(text string) int {{
\treturn {length_code(LENGTHS, wire)}
}}
"""


def emit(model: Model) -> str:
    def ident(name: str) -> str:
        return name if model.is_public(name) else name[:1].lower() + name[1:]

    parts = [emit_enum(e, ident) for e in model.enums]
    parts += [emit_object(o, model.unions_of(o), ident) for o in model.objects]
    parts += [emit_union(u, ident) for u in model.unions]
    return HEADER + constants(model.wire) + "\n" + "\n".join(parts)


def go_type(type_: Type, ident: Callable[[str], str]) -> str:
    match type_:
        case Constrained(kind):
            return GO_TYPES[kind]
        case Enum(_, name):
            return ident(name)
        case Free():
            return "map[string]any"
        case Array(item):
            return f"[]{go_type(item, ident)}"
        case Ref(name):
            return ident(name)
        case _:
            return GO_TYPES[type_]


def bound(value: float | None) -> str:
    return "noBound" if value is None else f"at({value!r})"


def parser(type_: Type, ident: Callable[[str], str]) -> str:
    match type_:
        case Constrained("string", _, _, _, min_length):
            return f"limitString(parseString, {min_length or 0})"
        case Constrained(kind, minimum, exclusive_minimum, exclusive_maximum, _):
            return f"limitNumeric({PARSERS[kind]}, {bound(minimum)}, {bound(exclusive_minimum)}, {bound(exclusive_maximum)})"
        case Const(value):
            return f'parseConst("{value}")'
        case Enum(_, name):
            return f"{ident(name)}FromJSON"
        case Free():
            return "parseFree"
        case Array(item):
            return f"parseArray({parser(item, ident)})"
        case Ref(name):
            return f"{ident(name)}FromJSON"
        case _:
            return PARSERS[type_]


def is_plain(type_: Type) -> bool:
    match type_:
        case Free() | Array():
            return False
        case _:
            return True


def dump(type_: Type, expr: str, ident: Callable[[str], str]) -> str:
    match type_:
        case Enum():
            return f"string({expr})"
        case Ref():
            return f"{expr}.ToJSON()"
        case Free():
            return f"deepCopy({expr})"
        case Array(item):
            return f"mapList({expr}, func(x {go_type(item, ident)}) any {{ return {dump(item, 'x', ident)} }})"
        case _:
            return expr


def emit_enum(enum: Enum, ident: Callable[[str], str]) -> str:
    name = ident(enum.name)
    names = [name + n for n in enum.value_names]
    consts = "\n".join(f'\t{n} {name} = "{v}"' for n, v in zip(names, enum.values, strict=True))
    cases = ", ".join(names)
    return f"""
type {name} string

const (
{consts}
)

func {name}FromJSON(value any) ({name}, error) {{
	switch parsed := {name}(fmt.Sprint(value)); parsed {{
	case {cases}:
		return parsed, nil
	}}
	return "", fmt.Errorf("unexpected value %v", value)
}}
"""


def emit_object(obj: Object, unions: list[str], ident: Callable[[str], str]) -> str:
    name = ident(obj.name)
    decls = []
    for f in obj.typed:
        t = go_type(f.type, ident)
        decls.append(f"\t{field_name(f.name)} {t if f.required or not is_plain(f.type) else '*' + t}")
    reads = []
    inits = []
    for i, f in enumerate(obj.typed):
        if f.required:
            call = "required"
        elif is_plain(f.type):
            call = "optional"
        else:
            call = "optionalNil"
        read = parser(f.type, ident)
        if f.tolerant:
            t = go_type(f.type, ident)
            read = f"tolerant({read}, func(raw map[string]any) {t} {{ return {t}{{Raw: copyMap(raw)}} }})"
        reads.append(
            f'\tv{i}, err := {call}(obj, "{f.name}", {read})\n\tif err != nil {{\n\t\treturn {name}{{}}, err\n\t}}'
        )
        inits.append(f"{field_name(f.name)}: v{i}")
    checks = "".join(
        f'\tif _, err := required(obj, "{f.name}", {parser(f.type, ident)}); err != nil {{\n\t\treturn {name}{{}}, err\n\t}}\n'
        for f in obj.consts
    )
    if obj.exactly_one:
        keys = ", ".join(f'"{k}"' for k in obj.exactly_one)
        checks += f"\tif err := exactlyOne(obj, {keys}); err != nil {{\n\t\treturn {name}{{}}, err\n\t}}\n"
    writes = []
    for f in obj.typed:
        field = f"v.{field_name(f.name)}"
        if f.required:
            writes.append(
                f'\tputNumber(out, "{f.name}", {field})' if is_number(f.type) else f'\tout["{f.name}"] = {dump(f.type, field, ident)}'
            )
        else:
            absent = f'\n\t}} else {{\n\t\tdelete(out, "{f.name}")\n\t}}'
            if is_plain(f.type):
                put = f'putNumber(out, "{f.name}", *{field})' if is_number(f.type) else f'out["{f.name}"] = {dump(f.type, "(*" + field + ")", ident)}'
            else:
                put = f'out["{f.name}"] = {dump(f.type, field, ident)}'
            writes.append(f"\tif {field} != nil {{\n\t\t{put}{absent}")
    writes += [f'\tout["{f.name}"] = "{f.type.value}"' for f in obj.consts]
    inits.append("Raw: copyMap(obj)")
    markers = "\n".join(f"func ({name}) is{u}() {{}}" for u in unions)
    first = "\n".join(reads)
    return f"""
type {name} struct {{
{chr(10).join(decls)}
	Raw map[string]any
}}

func {name}FromJSON(value any) ({name}, error) {{
	obj, err := parseObject(value)
	if err != nil {{
		return {name}{{}}, err
	}}
{checks}{first}
	return {name}{{{", ".join(inits)}}}, nil
}}

func (v {name}) ToJSON() any {{
	out := copyMap(v.Raw)
{chr(10).join(writes)}
	return out
}}

{markers}
"""


def condition(variant: Variant) -> str | None:
    match variant.match:
        case Tag(value):
            return f'obj["type"] == "{value}"'
        case Key(name):
            return f'hasKey(obj, "{name}")'
        case Always():
            return None


def emit_union(union: Union, ident: Callable[[str], str]) -> str:
    name = union.name
    shown = ident(name)
    exported = shown == name
    unknown_name = ("Unknown" if exported else "unknown") + name
    decode_name = ("Decode" if exported else "decode") + name
    branches = []
    for v in union.variants:
        body = f"\t\tparsed, err := {ident(v.name)}FromJSON(value)\n\t\tif err != nil {{\n\t\t\treturn nil, err\n\t\t}}\n\t\treturn parsed, nil"
        if isinstance(v.match, Key):
            keys = ", ".join(f'"{k}"' for k in union.selectors)
            body = f"\t\tif err := exactlyOne(obj, {keys}); err != nil {{\n\t\t\treturn nil, err\n\t\t}}\n" + body
        cond = condition(v)
        branches.append(f"\tif {cond} {{\n{body}\n\t}}" if cond else body.replace("\t\t", "\t"))
    tail = "" if any(condition(v) is None for v in union.variants) else '\treturn nil, fmt.Errorf("no variant matches")\n'
    unknown = ""
    if union.open:
        unknown = f"""
type {unknown_name} struct {{
	Raw map[string]any
}}

func ({unknown_name}) is{name}() {{}}

func (u {unknown_name}) ToJSON() any {{
	return copyMap(u.Raw)
}}

func {decode_name}(value any) {shown} {{
	if !within(value, maxDepth) {{
		return {unknown_name}{{Raw: map[string]any{{}}}}
	}}
	parsed, err := {shown}FromJSON(value)
	if err != nil {{
		raw, _ := value.(map[string]any)
		return {unknown_name}{{Raw: copyMap(raw)}}
	}}
	return parsed
}}
"""
    return f"""
type {shown} interface {{
	ToJSON() any
	is{name}()
}}

func {shown}FromJSON(value any) ({shown}, error) {{
	obj, err := parseObject(value)
	if err != nil {{
		return nil, err
	}}
{chr(10).join(branches)}
{tail}}}
{unknown}"""
