
import re

import pytest

from codegen import EMITTERS, generate
from conftest import load_python, schema, schema_error

RUST_KEYWORDS = (
    *("as", "break", "const", "continue", "crate", "else", "enum", "extern", "false", "fn", "for", "if", "impl", "in", "let"),
    *("loop", "match", "mod", "move", "mut", "pub", "ref", "return", "self", "Self", "static", "struct", "super", "trait"),
    *("true", "type", "unsafe", "use", "where", "while", "async", "await", "dyn", "abstract", "become", "box", "do"),
    *("final", "macro", "override", "priv", "typeof", "unsized", "virtual", "yield", "try", "gen"),
)


def thing(**properties) -> dict:
    return {"thing": schema("thing", {"type": "object", "properties": properties})}


def text() -> dict:
    return {"type": "string"}


def rejects(schemas: dict, kind: str, location: str, language: str | None = None) -> None:
    emitters = EMITTERS if language is None else {language: EMITTERS[language]}
    with schema_error(kind, location):
        generate(schemas, (), None, emitters)


CAMERA = {"camera": schema("camera", {"type": "object", "properties": {"x": text()}})}
UNWRITABLE = ["a\\tb", 'a"b', "a'b", "a\tb", "a\nb"]

REJECTED = [
    pytest.param(thing(**{"foo-bar": text()}), "property_not_identifier", "thing.json#/properties/foo-bar", None, id="a property name with a hyphen"),
    pytest.param(thing(**{"foo bar": text()}), "property_not_identifier", "thing.json#/properties/foo bar", None, id="a property name with a space"),
    pytest.param(thing(**{"1st": text()}), "property_not_identifier", "thing.json#/properties/1st", None, id="a property name with a leading digit"),
    pytest.param(thing(**{"_id": text()}), "property_not_identifier", "thing.json#/properties/_id", None, id="a property name with a leading underscore"),
    pytest.param(thing(**{"café": text()}), "property_not_identifier", "thing.json#/properties/café", None, id="a property name with an accent"),
    pytest.param(thing(**{"fooBar": text(), "FooBar": text()}), "property_collision", "thing.json#", "go", id="fooBar and FooBar in go"),
    pytest.param(thing(**{"from": text(), "from_": text()}), "property_collision", "thing.json#", "python", id="from and from_ in python"),
    pytest.param(thing(**{"self": text(), "self_": text()}), "property_collision", "thing.json#", "rust", id="self and self_ in rust"),
    pytest.param(thing(**{"sourceWidth": text(), "source_width": text()}), "property_collision", "thing.json#", "csharp", id="sourceWidth and source_width in csharp"),
    pytest.param(thing(**{"sourceWidth": text(), "source_width": text()}), "property_collision", "thing.json#", "go", id="sourceWidth and source_width in go"),
    pytest.param(thing(**{"sourceWidth": text(), "source_width": text()}), "property_collision", "thing.json#", "python", id="sourceWidth and source_width in python"),
    pytest.param(thing(**{"sourceWidth": text(), "source_width": text()}), "property_collision", "thing.json#", "rust", id="sourceWidth and source_width in rust"),
    pytest.param(thing(raw=text()), "property_reserved", "thing.json#/properties/raw", "python", id="the python member raw"),
    pytest.param(thing(to_json=text()), "property_reserved", "thing.json#/properties/to_json", "python", id="the python member to_json"),
    pytest.param(thing(staticmethod=text()), "property_reserved", "thing.json#/properties/staticmethod", "python", id="the python member staticmethod"),
    pytest.param(thing(field=text()), "property_reserved", "thing.json#/properties/field", "python", id="the python member field"),
    pytest.param(thing(dict=text()), "property_reserved", "thing.json#/properties/dict", "python", id="the python member dict"),
    pytest.param(thing(toJSON=text()), "property_reserved", "thing.json#/properties/toJSON", "go", id="the go member toJSON"),
    pytest.param(thing(toString=text()), "property_reserved", "thing.json#/properties/toString", "csharp", id="the csharp member toString"),
    pytest.param(thing(wire=text()), "property_reserved", "thing.json#/properties/wire", "csharp", id="the csharp member wire"),
    pytest.param(thing(raw=text()), "property_reserved", "thing.json#/properties/raw", "rust", id="the rust member raw"),
    pytest.param(thing(raw=text()), "property_reserved", "thing.json#/properties/raw", "go", id="the go member raw"),
    pytest.param(thing(raw=text()), "property_reserved", "thing.json#/properties/raw", "csharp", id="the csharp member raw"),
    pytest.param(thing(clone=text()), "property_reserved", "thing.json#/properties/clone", "csharp", id="the csharp member clone"),
    pytest.param(thing(decode=text()), "property_reserved", "thing.json#/properties/decode", "csharp", id="the csharp member decode"),
    pytest.param(CAMERA | thing(Camera=text(), lenses={"type": "array", "items": {"$ref": "camera.json"}}), "property_reserved", "thing.json#/properties/Camera", "csharp", id="a csharp type an array field reads"),
    pytest.param(thing(mode={"enum": ["on"]}, thingModeWire=text()), "property_reserved", "thing.json#/properties/thingModeWire", "csharp", id="a csharp enum decoder"),
    pytest.param(CAMERA | {"base": schema("base", {"type": "object", "properties": {"Camera": text()}}), "thing": schema("thing", {"type": "object", "properties": {"lens": {"$ref": "camera.json"}}, "allOf": [{"$ref": "base.json"}]})}, "property_reserved", "base.json#/properties/Camera", "csharp", id="a property of an all_of base"),
    pytest.param(thing(modes={"type": "array", "items": {"enum": ["1x"]}}), "enum_value_not_identifier", "thing.json#/properties/modes/items", None, id="an enum value in array items"),
    pytest.param(thing(mode={"enum": ["on", "1x"]}), "enum_value_not_identifier", "thing.json#/properties/mode", None, id="an enum value named a digit first"),
    pytest.param(thing(mode={"enum": ["on", "-"]}), "enum_value_not_identifier", "thing.json#/properties/mode", None, id="an enum value named a hyphen first"),
    pytest.param(thing(mode={"enum": ["on", ""]}), "enum_value_not_identifier", "thing.json#/properties/mode", None, id="an empty enum value"),
    pytest.param(thing(mode={"enum": ["a-b", "a_b"]}), "enum_value_collision", "thing.json#/properties/mode", "rust", id="enum values a-b and a_b"),
    pytest.param(thing(mode={"enum": ["A", "a"]}), "enum_value_collision", "thing.json#/properties/mode", "rust", id="enum values A and a"),
    pytest.param(thing(mode={"enum": ["fromJSON"]}), "enum_value_reserved", "thing.json#/properties/mode", "go", id="an enum value that becomes a generated name"),
    pytest.param({"command": schema("command", {"oneOf": [{"type": "object", "properties": {"type": {"const": "get-graph"}}, "required": ["type"]}]})}, "variant_name_not_identifier", "command.json#/oneOf/0", None, id="an inline variant tag that is no type name"),
    *(pytest.param(thing(mode={"enum": [value]}), "bad_literal", "thing.json#/properties/mode", None, id=f"enum value {value!r}") for value in UNWRITABLE),
    *(pytest.param(thing(kind={"const": value}), "bad_literal", "thing.json#/properties/kind", None, id=f"const value {value!r}") for value in UNWRITABLE),
    *(pytest.param(thing(**{key: {"const": "v"}}), "bad_literal", f"thing.json#/properties/{key}", None, id=f"const key {key!r}") for key in UNWRITABLE),
]


@pytest.mark.parametrize("schemas, kind, location, language", REJECTED)
def test_a_name_a_language_cannot_write_is_rejected(schemas, kind, location, language):
    rejects(schemas, kind, location, language)


def test_a_csharp_property_named_like_the_owner_gets_a_value_suffix():
    assert "string? ThingValue = null" in generate(thing(thing=text()), (), None)["csharp"]


def test_a_csharp_property_named_like_its_own_type_is_accepted():
    schemas = {"camera": schema("camera", {"type": "object", "properties": {"x": text()}})}
    schemas |= thing(camera={"$ref": "camera.json"}, cameras={"type": "array", "items": {"$ref": "camera.json"}})

    assert "csharp" in generate(schemas, (), None)


def test_const_property_keys_need_not_be_identifiers():
    generated = generate(thing(**{"x-kind": {"const": "v"}, "_tag": {"const": "w"}, "1st": {"const": "z"}}), (), None)

    assert 'out["x-kind"] = "v"' in generated["go"]


def test_a_python_keyword_property_is_renamed_and_keeps_its_wire_key():
    protocol = load_python(generate(thing(**{"from": text(), "class": text(), "None": text()}), (), None)["python"])
    wire = {"from": "a", "class": "b", "None": "c", "extra": 1}

    value = protocol.Thing.from_json(wire)

    assert (value.from_, value.class_, value.none) == ("a", "b", "c")
    assert value.to_json() == wire


@pytest.mark.parametrize("keyword", RUST_KEYWORDS)
def test_a_rust_keyword_property_is_escaped_and_keeps_its_wire_key(keyword):
    rust = generate(thing(**{keyword: text()}), (), None)["rust"]

    name = keyword.lower()
    escaped = f"{name}_" if name in ("crate", "self", "super") else f"r#{name}"
    assert f"    pub {escaped}: Option<String>," in rust
    assert f'optional(obj, "{keyword}", parse_string)' in rust


CONVENTION_WIRES = ("source_width", "classLabel", "trackId", "worldX", "k1", "assetIDs", "URLPath")
SNAKE = ("source_width", "class_label", "track_id", "world_x", "k1", "asset_ids", "url_path")
DECLARATIONS = {
    "csharp": (r"string\? {} = null", ("SourceWidth", "ClassLabel", "TrackId", "WorldX", "K1", "AssetIds", "UrlPath")),
    "go": (r"\t{}\s+\*string\n", ("SourceWidth", "ClassLabel", "TrackID", "WorldX", "K1", "AssetIDs", "URLPath")),
    "python": (r"    {}: str \| None = None\n", SNAKE),
    "rust": (r"    pub {}: Option<String>,\n", SNAKE),
}


@pytest.mark.parametrize("language", DECLARATIONS)
def test_wire_names_in_either_case_follow_each_language_convention(language):
    code = generate(thing(**{wire: text() for wire in CONVENTION_WIRES}), (), None)[language]
    pattern, names = DECLARATIONS[language]

    for name in names:
        assert re.search(pattern.format(name), code), name
    for wire in CONVENTION_WIRES:
        assert f'"{wire}"' in code or f"'{wire}'" in code


def test_a_rust_enum_value_named_self_is_escaped():
    rust = generate(thing(mode={"enum": ["self"]}), (), None)["rust"]

    assert '            Some("self") => Ok(ThingMode::Self_),' in rust
