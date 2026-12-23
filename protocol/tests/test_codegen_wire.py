import dataclasses

import pytest

from codegen import EMITTERS
from codegen.model import parse
from conftest import ping, schema


def schemas() -> dict:
    thing = schema(
        "thing",
        {
            "type": "object",
            "properties": {
                "type": {"const": "thing"},
                "id": {"type": "string", "minLength": 2},
                "count": {"type": "integer"},
                "extra": {"type": "object"},
            },
            "required": ["type", "id"],
        },
    )
    return {"message": schema("message", {"oneOf": [{"$ref": "thing.json"}, {"$ref": "ping.json"}]}), "thing": thing, "ping": ping()}


@pytest.mark.parametrize("language", EMITTERS)
def test_every_emitter_takes_the_bounds_from_the_model(language):
    model = parse(schemas(), ("message",))
    changed = dataclasses.replace(model, wire=dataclasses.replace(model.wire, integer_minimum=-12345, integer_maximum=6789, max_depth=97))

    default, mutated = EMITTERS[language].emit(model), EMITTERS[language].emit(changed)

    assert all(literal in default for literal in ("9223372036854775807", "-9223372036854775808"))
    assert all(literal not in mutated for literal in ("9223372036854775807", "9223372036854775808", "9.2e18", "19"))
    assert all(literal in mutated for literal in ("-12345", "6789", "97"))
