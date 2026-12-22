"""`raw` holds the JSON a value was read from, so a value a caller builds has none to give."""

import json

import pytest

from codegen import ROOTS, generate, load_schemas
from codegen.model import parse
from conftest import SCHEMA_DIR, schema


def obj(name: str, required: tuple[str, ...] = (), **properties) -> dict:
    return schema(name, {"type": "object", "properties": properties, "required": list(required)})


def ref(name: str) -> dict:
    return {"$ref": f"{name}.json"}


SCHEMAS = {
    "command": schema("command", {"oneOf": [ref("send")]}),
    "message": schema("message", {"oneOf": [ref("start")]}),
    "send": obj("send", ("type",), type={"const": "send"}, shapes={"type": "array", "items": ref("shape")}, hidden=ref("hidden")),
    "shape": schema("shape", {"oneOf": [ref("round")]}),
    "round": obj("round", ("type", "radius"), type={"const": "round"}, radius={"type": "number"}, style=ref("style")),
    "style": obj("style", color={"type": "string"}),
    "hidden": obj("hidden", note={"type": "string"}),
    "start": obj("start", ("type",), type={"const": "start"}, seen=ref("seen"), style=ref("style")),
    "seen": obj("seen", at={"type": "number"}),
}
PUBLIC = ("shape", "round", "style", "start", "seen")


def declaration(language: str, opening: str) -> str:
    """The generated type that starts with `opening`, up to the first line that closes it."""
    source = generate(SCHEMAS, ROOTS, PUBLIC)[language]
    return source[source.index(opening) :].split("\n}", 1)[0]


def test_a_caller_builds_the_public_types_a_command_can_hold():
    assert parse(SCHEMAS, ROOTS, public=PUBLIC).built == {"Shape", "Round", "Style"}


@pytest.mark.parametrize(
    "name, built",
    [("RoiRectangle", True), ("RoiContourPoint", True), ("CameraExtrinsicsRotation", True), ("SourceDefaults", True), ("ComponentParams", True)]
    + [("Prediction", False), ("Point", False), ("StartMessage", False), ("QueuedMessage", False), ("SetSource", False)],
)
def test_the_real_schemas_sort_a_type_by_who_makes_it(name, built):
    public = json.loads((SCHEMA_DIR.parent / "public.json").read_text(encoding="utf-8"))

    assert (name in parse(load_schemas(SCHEMA_DIR), ROOTS, public=public).built) is built


@pytest.mark.parametrize("name", ["Round", "Style"])
def test_node_makes_raw_optional_on_a_type_a_caller_builds(name):
    assert "readonly raw?: JsonObject" in declaration("node", f"export interface {name} {{")


@pytest.mark.parametrize("name", ["Seen", "Start", "Hidden", "Send"])
def test_node_requires_raw_on_every_other_type(name):
    assert "readonly raw: JsonObject" in declaration("node", f"export interface {name} {{")


def test_rust_gives_a_built_type_with_no_required_member_a_default():
    source = generate(SCHEMAS, ROOTS, PUBLIC)["rust"]

    assert "#[derive(Debug, Clone, PartialEq, Default)]\npub struct Style {" in source


def test_rust_gives_a_built_type_with_a_required_member_a_constructor_that_takes_it():
    assert "pub fn new(radius: f64) -> Round {" in declaration("rust", "impl Round {")


def test_rust_gives_a_built_type_with_a_required_member_no_default():
    source = generate(SCHEMAS, ROOTS, PUBLIC)["rust"]

    assert "#[derive(Debug, Clone, PartialEq)]\npub struct Round {" in source


@pytest.mark.parametrize("name", ["Seen", "Start"])
def test_rust_gives_a_type_that_is_only_read_neither(name):
    source = generate(SCHEMAS, ROOTS, PUBLIC)["rust"]

    assert f"#[derive(Debug, Clone, PartialEq)]\npub struct {name} {{" in source
    assert "pub fn new(" not in declaration("rust", f"impl {name} {{")
