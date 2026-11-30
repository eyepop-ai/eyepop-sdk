import pytest

from codegen import generate
from conftest import load_python, schema


def obj(name: str, tag: str | None = None, **properties) -> dict:
    props = {"id": {"type": "string"}, **properties}
    if tag:
        props["type"] = {"const": tag}
    return schema(name, {"type": "object", "properties": props, "required": ["id", *(["type"] if tag else [])]})


def union(name: str, *variants: str) -> dict:
    return schema(name, {"oneOf": [{"$ref": f"{variant}.json"} for variant in variants]})


SCHEMAS = {
    "shown": obj("shown", level={"enum": ["low", "high"]}, part={"$ref": "part.json"}),
    "part": obj("part"),
    "hidden": obj("hidden", mode={"enum": ["a", "b"]}),
    "start": obj("start", "start"),
    "pong": obj("pong", "pong"),
    "setPop": obj("setPop", "setPop"),
    "command": union("command", "setPop"),
    "message": union("message", "start", "pong"),
    "jobMessage": union("jobMessage", "start"),
}
ROOTS = ("command", "message")


def csharp(public) -> str:
    return generate(SCHEMAS, ROOTS, public)["csharp"]


def go(public) -> str:
    return generate(SCHEMAS, ROOTS, public)["go"]


def test_a_public_list_names_a_schema_that_does_not_exist():
    with pytest.raises(ValueError, match="public list names 'missing', which is not a schema"):
        csharp(["shown", "missing"])


def test_csharp_marks_what_the_list_does_not_name_internal():
    source = csharp(["shown", "part", "start", "jobMessage"])

    assert "public sealed record Shown(" in source
    assert "internal sealed record Hidden(" in source
    assert "internal sealed record SetPop(" in source


def rust(public) -> str:
    return generate(SCHEMAS, ROOTS, public)["rust"]


def test_rust_marks_what_the_list_does_not_name_pub_crate():
    source = rust(["shown", "part", "start", "jobMessage"])

    assert "pub struct Shown {" in source
    assert "pub enum ShownLevel {" in source
    assert "pub(crate) struct Hidden {" in source
    assert "pub(crate) enum HiddenMode {" in source
    assert "pub(crate) enum Command {" in source
    assert "pub enum JobMessage {" in source


def test_without_a_list_every_rust_type_stays_pub():
    assert "pub(crate) struct" not in rust(None)


def test_an_enum_is_public_with_the_schema_that_defines_it():
    source = csharp(["shown", "part"])

    assert "public enum ShownLevel" in source
    assert "public static class ShownLevelWire" in source


def test_a_public_type_that_holds_an_internal_one_fails():
    with pytest.raises(ValueError, match="public type Shown holds Part, which is not on the public list"):
        csharp(["shown"])


def test_a_public_union_with_an_internal_variant_fails():
    with pytest.raises(ValueError, match="public type Message has the variant Pong, which is not on the public list"):
        csharp(["start", "message"])


def test_a_variant_of_a_public_union_and_of_an_internal_one_sits_under_the_public_one():
    source = csharp(["start", "jobMessage"])

    assert "public abstract record JobMessage" in source
    assert "public sealed record Start(string Id, JsonObject? Raw = null) : JobMessage, IMessage" in source


def test_an_internal_union_that_holds_public_variants_is_an_interface_not_their_base_type():
    source = csharp(["start", "jobMessage"])

    assert "internal interface IMessage\n{\n    JsonNode ToJson();\n}" in source
    assert "internal static class MessageWire" in source
    assert "public static IMessage Decode(JsonNode? value)" in source
    assert "internal sealed record UnknownMessage(JsonObject Raw) : IMessage" in source
    assert "internal sealed record Pong(string Id, JsonObject? Raw = null) : IMessage" in source
    assert "ToJson(object" not in source


def test_an_enum_of_an_unlisted_schema_is_internal():
    source = csharp(["start", "jobMessage"])

    assert "internal enum HiddenMode" in source
    assert "internal static class HiddenModeWire" in source


def test_a_public_type_holding_a_list_of_an_internal_one_fails():
    bag = obj("bag", parts={"type": "array", "items": {"$ref": "hidden.json"}})

    with pytest.raises(ValueError, match="public type Bag holds Hidden, which is not on the public list"):
        generate({**SCHEMAS, "bag": bag}, ROOTS, ["bag"])


def test_without_a_list_every_type_stays_public():
    assert "internal sealed record" not in csharp(None)


def test_an_empty_public_list_fails():
    with pytest.raises(ValueError, match="the public list is empty"):
        csharp([])


def test_a_listed_schema_that_defines_no_type_fails():
    scalar = schema("code", {"type": "string"})

    with pytest.raises(ValueError, match="public list names 'code', which defines no type"):
        generate({**SCHEMAS, "code": scalar}, ROOTS, ["start", "jobMessage", "code"])


def python(public):
    return load_python(generate(SCHEMAS, ROOTS, public)["python"])


def test_python_prefixes_what_the_list_does_not_name_with_an_underscore():
    protocol = python(["shown", "part", "start", "jobMessage"])

    assert hasattr(protocol, "Shown")
    assert hasattr(protocol, "_Hidden")
    assert not hasattr(protocol, "Hidden")
    assert hasattr(protocol, "_SetPop")


def test_python_prefixes_an_internal_union_its_unknown_variant_and_its_decoder():
    protocol = python(["start", "jobMessage"])

    assert hasattr(protocol, "JobMessage")
    assert hasattr(protocol, "decode_jobmessage")
    assert hasattr(protocol, "_Message")
    assert hasattr(protocol, "_UnknownMessage")
    assert hasattr(protocol, "_decode_message")
    assert not hasattr(protocol, "decode_message")


def test_a_public_python_type_refers_to_the_types_it_holds_by_their_public_names():
    protocol = python(["shown", "part", "start", "jobMessage"])

    assert protocol.Shown.from_json({"id": "s", "level": "low", "part": {"id": "p"}}).part == protocol.Part(id="p")


def test_go_unexports_what_the_list_does_not_name():
    source = go(["shown", "part", "start", "jobMessage"])

    assert "type Shown struct" in source
    assert "type hidden struct" in source
    assert "func hiddenFromJSON(" in source
    assert "type setPop struct" in source
    assert "type command interface" in source
    assert "func decodeCommand(" in source
    assert "type unknownCommand struct" in source
    assert "type Hidden" not in source


def test_go_unexports_the_enum_of_an_unlisted_schema_and_its_constants():
    source = go(["start", "jobMessage"])

    assert "type hiddenMode string" in source
    assert 'hiddenModeA hiddenMode = "a"' in source
    assert "func hiddenModeFromJSON(" in source


def test_go_exports_the_enum_of_a_listed_schema():
    source = go(["shown", "part"])

    assert "type ShownLevel string" in source
    assert 'ShownLevelLow ShownLevel = "low"' in source


def test_go_variant_of_a_public_union_and_of_an_unexported_one_implements_both():
    source = go(["start", "jobMessage"])

    assert "func (Start) isJobMessage() {}" in source
    assert "func (Start) isMessage() {}" in source
    assert "type message interface" in source
    assert "func decodeMessage(" in source


def test_go_without_a_list_every_type_stays_exported():
    source = go(None)

    assert "type hidden " not in source
    assert "type Hidden struct" in source


def test_csharp_lists_the_tags_of_each_open_union_and_none_for_a_closed_one():
    source = csharp(["start", "jobMessage"])

    assert 'public static readonly IReadOnlySet<string> KnownTags = new HashSet<string> { "start", "pong" };' in source
    assert 'KnownTags = new HashSet<string> { "setPop" };' in source
    assert source.count("KnownTags") == 2


def test_csharp_lists_the_names_of_the_public_types_it_wrote():
    source = csharp(["shown", "part", "start", "jobMessage"])

    # `shown` has an enum, whose static reader class is public too; a type the list does not name is left out.
    assert 'Names = new HashSet<string> { "JobMessage", "Part", "Shown", "ShownLevel", "ShownLevelWire", "Start" };' in source
