import pytest

from codegen import generate
from conftest import load_python, schema, schema_error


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
    "runMessage": union("runMessage", "start"),
}
ROOTS = ("command", "message")


def csharp(public) -> str:
    return generate(SCHEMAS, ROOTS, public)["csharp"]


FOUR = ["shown", "part", "start", "runMessage"]
TWO = ["start", "runMessage"]

# The language, the public list, and what the generated source must and must not hold.
WRITTEN = [
    pytest.param("csharp", FOUR, ["public sealed record Shown(", "internal sealed record Hidden(", "internal sealed record SetPop("], [],
                 id="csharp marks what the list does not name internal"),
    pytest.param("csharp", ["shown", "part"], ["public enum ShownLevel", "internal static class ShownLevelWire"], [],
                 id="csharp enum is public with its schema and its wire codec is not"),
    pytest.param("csharp", TWO, ["public abstract record RunMessage", "public sealed record Start(string Id, JsonObject? Raw = null) : RunMessage, IMessage"], [],
                 id="csharp variant of a public and an internal union sits under the public one"),
    pytest.param("csharp", TWO, [
        "internal interface IMessage\n{\n    JsonNode ToJson();\n}",
        "internal static class MessageWire",
        "public static IMessage Decode(JsonNode? value)",
        "internal sealed record UnknownMessage(JsonObject Raw) : IMessage",
        "internal sealed record Pong(string Id, JsonObject? Raw = null) : IMessage",
    ], ["ToJson(object"], id="csharp internal union with public variants is an interface"),
    pytest.param("csharp", TWO, ["internal enum HiddenMode", "internal static class HiddenModeWire"], [],
                 id="csharp enum of an unlisted schema is internal"),
    # `shown` has an enum, whose static reader class stays internal; a type the list does not name is left out.
    pytest.param("csharp", FOUR, ['Names = new HashSet<string> { "Part", "RunMessage", "Shown", "ShownLevel", "Start" };'], [],
                 id="csharp lists the names of its public types"),
    pytest.param("rust", FOUR, [
        "pub struct Shown {", "pub enum ShownLevel {", "pub(crate) struct Hidden {", "pub(crate) enum HiddenMode {",
        "pub(crate) enum Command {", "pub enum RunMessage {",
    ], [], id="rust marks what the list does not name pub crate"),
    pytest.param("go", FOUR, [
        "type Shown struct", "type hidden struct", "func hiddenFromJSON(", "type setPop struct",
        "type command interface", "func decodeCommand(", "type unknownCommand struct",
    ], ["type Hidden"], id="go unexports what the list does not name"),
    pytest.param("go", TWO, ["type hiddenMode string", 'hiddenModeA hiddenMode = "a"', "func hiddenModeFromJSON("], [],
                 id="go unexports the enum of an unlisted schema"),
    pytest.param("go", ["shown", "part"], ["type ShownLevel string", 'ShownLevelLow ShownLevel = "low"'], [],
                 id="go exports the enum of a listed schema"),
    pytest.param("go", TWO, ["func (Start) isRunMessage() {}", "func (Start) isMessage() {}", "type message interface", "func decodeMessage("], [],
                 id="go variant of a public and an unexported union implements both"),
    pytest.param("node", FOUR, ["new Set(['Part', 'RunMessage', 'Shown', 'ShownLevel', 'Start'])"], [],
                 id="node lists the names of its public types"),
    pytest.param("node", ["start", "runMessage", "pong", "message"], ["'UnknownMessage'"], [],
                 id="node lists the unknown variant of a public open union"),
    pytest.param("node", FOUR, [
        "export interface Shown {", "export interface Hidden {", "export type HiddenMode = 'a' | 'b'",
        "export function decodeCommand(", "export interface UnknownCommand {",
    ], [], id="node writes every type"),
]


@pytest.mark.parametrize("language, public, present, absent", WRITTEN)
def test_a_language_writes_each_type_as_public_or_not(language, public, present, absent):
    source = generate(SCHEMAS, ROOTS, public)[language]

    assert [text for text in present if text not in source] == []
    assert [text for text in absent if text in source] == []


def test_a_public_list_names_a_schema_that_does_not_exist():
    with schema_error("public_unknown", ""):
        csharp(["shown", "missing"])


def test_a_public_union_with_an_internal_variant_fails():
    with schema_error("public_variant_internal", ""):
        csharp(["start", "message"])


def test_a_public_type_holding_a_list_of_an_internal_one_fails():
    bag = obj("bag", parts={"type": "array", "items": {"$ref": "hidden.json"}})

    with schema_error("public_holds_internal", ""):
        generate({**SCHEMAS, "bag": bag}, ROOTS, ["bag"])


def test_an_empty_public_list_fails():
    with schema_error("public_empty", ""):
        csharp([])


def test_a_listed_schema_that_defines_no_type_fails():
    scalar = schema("code", {"type": "string"})

    with schema_error("public_no_type", ""):
        generate({**SCHEMAS, "code": scalar}, ROOTS, ["start", "runMessage", "code"])


def python(public):
    return load_python(generate(SCHEMAS, ROOTS, public)["python"])


def test_python_prefixes_what_the_list_does_not_name_with_an_underscore():
    protocol = python(["shown", "part", "start", "runMessage"])

    assert hasattr(protocol, "Shown")
    assert hasattr(protocol, "_Hidden")
    assert not hasattr(protocol, "Hidden")
    assert hasattr(protocol, "_SetPop")


def test_python_prefixes_an_internal_union_its_unknown_variant_and_its_decoder():
    protocol = python(["start", "runMessage"])

    assert hasattr(protocol, "RunMessage")
    assert hasattr(protocol, "decode_runmessage")
    assert hasattr(protocol, "_Message")
    assert hasattr(protocol, "_UnknownMessage")
    assert hasattr(protocol, "_decode_message")
    assert not hasattr(protocol, "decode_message")


def test_a_public_python_type_refers_to_the_types_it_holds_by_their_public_names():
    protocol = python(["shown", "part", "start", "runMessage"])

    assert protocol.Shown.from_json({"id": "s", "level": "low", "part": {"id": "p"}}).part == protocol.Part(id="p")


def test_csharp_lists_the_tags_of_each_open_union_and_none_for_a_closed_one():
    source = csharp(["start", "runMessage"])

    assert 'public static readonly IReadOnlySet<string> KnownTags = new HashSet<string> { "start", "pong" };' in source
    assert 'KnownTags = new HashSet<string> { "setPop" };' in source
    assert source.count("KnownTags") == 2
