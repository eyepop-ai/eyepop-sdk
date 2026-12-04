from types import SimpleNamespace

import pytest

from codegen import csharp, generate, go, python, rust, typescript
from codegen.model import WIRE_RULES, Naming, SchemaError
from conftest import holder, loose, ping, schema

ROOTS = ("message",)
PLAIN_NAMING = Naming(field=lambda owner, name: name, reserved=lambda field, fields: ())
PLAIN = {"message": schema("message", {"oneOf": [{"$ref": "ping.json"}]}), "ping": ping()}
TOLERANT = {
    "holder": holder({"$ref": "loose.json", "x-tolerant": True}),
    "loose": loose(),
    "message": schema("message", {"oneOf": [{"$ref": "holder.json"}]}),
}


def fake(*features: str, written: list | None = None) -> SimpleNamespace:
    def emit(model) -> str:
        if written is not None:
            written.append("emitted")
        return ""

    return SimpleNamespace(FEATURES=frozenset(features), NAMING=PLAIN_NAMING, emit=emit)


def test_an_emitter_missing_a_wire_rule_fails_generation_naming_it_and_the_rule():
    with pytest.raises(SchemaError, match=r"emitter 'node' does not implement: duplicate keys") as caught:
        generate(PLAIN, ROOTS, None, {"node": fake(*WIRE_RULES.keys() - {"duplicate keys"})})

    assert caught.value.kind == "missing_feature"


def test_an_emitter_missing_tolerant_fails_when_a_field_is_tolerant():
    with pytest.raises(SchemaError, match=r"emitter 'node' does not implement: tolerant") as caught:
        generate(TOLERANT, ROOTS, None, {"node": fake(*WIRE_RULES)})

    assert caught.value.kind == "missing_feature"


def test_an_emitter_missing_visibility_fails_when_a_public_list_is_given():
    with pytest.raises(SchemaError, match=r"emitter 'node' does not implement: visibility") as caught:
        generate(PLAIN, ROOTS, ["message", "ping"], {"node": fake(*WIRE_RULES)})

    assert caught.value.kind == "missing_feature"


def test_an_emitter_need_not_declare_a_feature_the_schemas_do_not_use():
    assert generate(PLAIN, ROOTS, None, {"node": fake(*WIRE_RULES)}) == {"node": ""}


def test_the_missing_features_of_every_emitter_are_named_and_no_emitter_writes_first():
    written: list = []

    with pytest.raises(SchemaError, match=r"emitter 'a' does not implement: tolerant.*emitter 'b' does not implement: tolerant, visibility") as caught:
        generate(
            {**TOLERANT, "message": schema("message", {"oneOf": [{"$ref": "holder.json"}]})},
            ROOTS,
            ["message", "holder", "loose"],
            {"a": fake(*WIRE_RULES, "visibility", written=written), "b": fake(*WIRE_RULES, written=written)},
        )

    assert caught.value.kind == "missing_feature"

    assert written == []


@pytest.mark.parametrize("emitter", [python, rust, go, csharp, typescript], ids=lambda e: e.__name__.split(".")[-1])
def test_a_real_emitter_declares_every_feature_the_model_can_use(emitter):
    assert emitter.FEATURES == {"tolerant", "visibility", *WIRE_RULES}


def test_the_five_real_emitters_generate_schemas_that_use_every_feature():
    assert set(generate(TOLERANT, ROOTS, ["message", "holder", "loose"])) == {"python", "rust", "go", "csharp", "node"}
