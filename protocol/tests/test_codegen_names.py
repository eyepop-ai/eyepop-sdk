
import re

import pytest

from codegen import EMITTERS, csharp, generate, go, rust
from codegen.model import parse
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


@pytest.mark.parametrize("name", ["foo-bar", "foo bar", "1st", "_id", "café"])
def test_a_property_that_is_not_a_plain_identifier_is_rejected(name):
    rejects(thing(**{name: text()}), "property_not_identifier", f"thing.json#/properties/{name}")


@pytest.mark.parametrize(
    "first, second, language",
    [
        ("fooBar", "FooBar", "go"),
        ("from", "from_", "python"),
        ("self", "self_", "rust"),
        *((first, second, language) for language in ("csharp", "go", "python", "rust") for first, second in [("sourceWidth", "source_width")]),
    ],
)
def test_two_properties_that_become_one_identifier_in_a_language_are_rejected(first, second, language):
    rejects(thing(**{first: text(), second: text()}), "property_collision", "thing.json#", language)


@pytest.mark.parametrize(
    "property, language",
    [
        ("raw", "python"),
        ("to_json", "python"),
        ("staticmethod", "python"),
        ("field", "python"),
        ("dict", "python"),
        ("toJSON", "go"),
        ("toString", "csharp"),
        ("wire", "csharp"),
    ],
)
def test_a_property_that_becomes_a_generated_member_is_rejected(property, language):
    rejects(thing(**{property: text()}), "property_reserved", f"thing.json#/properties/{property}", language)


@pytest.mark.parametrize(
    "emitter, property",
    [(rust, "raw"), (go, "raw"), (csharp, "raw"), (csharp, "clone"), (csharp, "decode")],
)
def test_each_language_rejects_its_own_generated_members(emitter, property):
    language = emitter.__name__.rsplit(".", 1)[1]

    with schema_error("property_reserved", f"thing.json#/properties/{property}"):
        parse(thing(**{property: text()}), (), {language: emitter.NAMING})


def test_a_csharp_variant_property_named_like_the_open_union_decoder_is_rejected():
    other = {"type": {"type": "string", "not": {"const": "ping"}}, "decode": text()}
    schemas = {
        "command": schema("command", {"oneOf": [{"$ref": "ping.json"}, {"$ref": "other.json"}]}),
        "ping": schema("ping", {"type": "object", "properties": {"type": {"const": "ping"}}, "required": ["type"], "additionalProperties": False}),
        "other": schema("other", {"type": "object", "properties": other, "required": ["type"], "additionalProperties": False}),
    }

    with schema_error("property_reserved", "other.json#/properties/decode"):
        generate(schemas, ("command",), None)


def test_a_csharp_property_named_like_the_owner_gets_a_value_suffix():
    assert "string? ThingValue = null" in generate(thing(thing=text()), (), None)["csharp"]


def test_a_csharp_property_named_like_a_type_another_field_reads_is_rejected():
    schemas = {"camera": schema("camera", {"type": "object", "properties": {"x": text()}})} | thing(Camera=text(), lens={"$ref": "camera.json"})

    rejects(schemas, "property_reserved", "thing.json#/properties/Camera", "csharp")


def test_a_csharp_property_named_like_a_type_an_array_field_reads_is_rejected():
    schemas = {"camera": schema("camera", {"type": "object", "properties": {"x": text()}})}
    schemas |= thing(Camera=text(), lenses={"type": "array", "items": {"$ref": "camera.json"}})

    rejects(schemas, "property_reserved", "thing.json#/properties/Camera", "csharp")


def test_a_csharp_property_named_like_an_enum_decoder_is_rejected():
    rejects(thing(mode={"enum": ["on"]}, thingModeWire=text()), "property_reserved", "thing.json#/properties/thingModeWire", "csharp")


def test_a_property_from_an_all_of_base_is_reported_at_the_base():
    schemas = {"camera": schema("camera", {"type": "object", "properties": {"x": text()}})}
    schemas["base"] = schema("base", {"type": "object", "properties": {"Camera": text()}})
    schemas["thing"] = schema("thing", {"type": "object", "properties": {"lens": {"$ref": "camera.json"}}, "allOf": [{"$ref": "base.json"}]})

    rejects(schemas, "property_reserved", "base.json#/properties/Camera", "csharp")


def test_an_enum_in_array_items_is_reported_at_the_items():
    rejects(thing(modes={"type": "array", "items": {"enum": ["1x"]}}), "enum_value_not_identifier", "thing.json#/properties/modes/items")


def test_a_csharp_property_named_like_its_own_type_is_accepted():
    schemas = {"camera": schema("camera", {"type": "object", "properties": {"x": text()}})}
    schemas |= thing(camera={"$ref": "camera.json"}, cameras={"type": "array", "items": {"$ref": "camera.json"}})

    assert "csharp" in generate(schemas, (), None)


@pytest.mark.parametrize("value", ["1x", "-", ""])
def test_an_enum_value_whose_name_does_not_start_with_a_letter_is_rejected(value):
    rejects(thing(mode={"enum": ["on", value]}), "enum_value_not_identifier", "thing.json#/properties/mode")


@pytest.mark.parametrize("values", [["a-b", "a_b"], ["A", "a"]])
def test_two_enum_values_that_become_one_identifier_are_rejected(values):
    rejects(thing(mode={"enum": values}), "enum_value_collision", "thing.json#/properties/mode", "rust")


def test_two_enum_values_that_become_one_escaped_rust_name_are_reported_with_that_name():
    rejects(thing(mode={"enum": ["self", "Self"]}), "enum_value_collision", "thing.json#/properties/mode", "rust")


UNWRITABLE = ["a\\tb", 'a"b', "a'b", "a\tb", "a\nb"]


@pytest.mark.parametrize("value", UNWRITABLE)
def test_an_enum_value_a_string_literal_cannot_hold_is_rejected(value):
    rejects(thing(mode={"enum": [value]}), "bad_literal", "thing.json#/properties/mode")


@pytest.mark.parametrize("value", UNWRITABLE)
def test_a_const_value_a_string_literal_cannot_hold_is_rejected(value):
    rejects(thing(kind={"const": value}), "bad_literal", "thing.json#/properties/kind")


@pytest.mark.parametrize("key", UNWRITABLE)
def test_a_const_property_key_a_string_literal_cannot_hold_is_rejected(key):
    rejects(thing(**{key: {"const": "v"}}), "bad_literal", f"thing.json#/properties/{key}")


def test_const_property_keys_need_not_be_identifiers():
    generated = generate(thing(**{"x-kind": {"const": "v"}, "_tag": {"const": "w"}, "1st": {"const": "z"}}), (), None)

    assert 'out["x-kind"] = "v"' in generated["go"]


def test_an_inline_variant_tag_that_cannot_form_a_type_name_is_rejected():
    variant = {"type": "object", "properties": {"type": {"const": "get-graph"}}, "required": ["type"]}

    rejects({"command": schema("command", {"oneOf": [variant]})}, "variant_name_not_identifier", "command.json#/oneOf/0")


def test_an_enum_value_that_becomes_a_generated_name_is_rejected():
    rejects(thing(mode={"enum": ["fromJSON"]}), "enum_value_reserved", "thing.json#/properties/mode", "go")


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
