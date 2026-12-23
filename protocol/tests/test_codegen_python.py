import dataclasses

import pytest

from conftest import load_python, ping, schema, schema_error
from codegen import generate


def python(schemas, roots=()):
    return load_python(generate(schemas, roots, None)["python"])


def note():
    return schema(
        "note",
        {
            "type": "object",
            "properties": {"id": {"type": "string"}, "text": {"type": "string"}},
            "required": ["id"],
        },
    )


@pytest.mark.parametrize(
    "bad",
    ["ping", {}, {"type": "ping"}, {"type": "ping", "id": 1}, {"type": "pong", "id": "p1"}],
    ids=["not-an-object", "empty", "missing-id", "id-not-a-string", "wrong-type-tag"],
)
def test_malformed_input_raises_value_error(bad):
    protocol = python({"ping": ping()})

    with pytest.raises(ValueError):
        protocol.Ping.from_json(bad)


def test_decoded_json_is_a_snapshot_of_the_input():
    protocol = python({"note": note()})
    data = {"id": "n1", "future": {"a": 1}}

    value = protocol.Note.from_json(data)
    data["future"]["a"] = 2

    assert value.to_json()["future"] == {"a": 1}


def test_encoded_json_does_not_alias_the_value():
    protocol = python({"note": note()})
    value = protocol.Note.from_json({"id": "n1", "future": {"a": 1}})

    value.to_json()["future"]["a"] = 3

    assert value.to_json()["future"] == {"a": 1}


def test_a_field_set_to_none_is_removed_from_the_retained_json():
    protocol = python({"note": note()})
    value = protocol.Note.from_json({"id": "n1", "text": "x"})

    assert dataclasses.replace(value, text=None).to_json() == {"id": "n1"}


def test_a_requested_root_that_is_not_a_union_is_rejected():
    with schema_error("root_not_union", ""):
        generate({"ping": ping()}, ("message",), None)


def holder_with_a_tolerant_part():
    holder = schema(
        "holder",
        {
            "type": "object",
            "properties": {"type": {"const": "holder"}, "part": {"$ref": "loose.json", "x-tolerant": True}},
            "required": ["type", "part"],
        },
    )
    loose = schema("loose", {"type": "object", "properties": {"note": {"type": "string"}}})
    either = schema("either", {"oneOf": [{"$ref": "holder.json"}]})
    return {"holder": holder, "loose": loose, "either": either}


def test_a_tolerant_member_that_cannot_be_read_decodes_to_an_object_holding_only_its_json():
    protocol = python(holder_with_a_tolerant_part(), roots=("either",))

    value = protocol.decode_either({"type": "holder", "part": {"note": 1, "future": 2}})

    assert isinstance(value, protocol.Holder)
    assert value.part.note is None
    assert value.part.raw == {"note": 1, "future": 2}


def test_a_tolerant_member_that_can_be_read_keeps_its_typed_fields():
    protocol = python(holder_with_a_tolerant_part(), roots=("either",))

    value = protocol.decode_either({"type": "holder", "part": {"note": "n"}})

    assert value.part.note == "n"


def test_a_tolerant_member_that_is_not_an_object_still_fails_the_message():
    protocol = python(holder_with_a_tolerant_part(), roots=("either",))

    assert isinstance(protocol.decode_either({"type": "holder", "part": 5}), protocol.UnknownEither)
