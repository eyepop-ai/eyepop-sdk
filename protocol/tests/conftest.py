import functools
import json
from contextlib import contextmanager
from pathlib import Path

import pytest

from codegen import load_schemas
from codegen.model import SchemaError
from validate import load_registry, validator

BASE = "https://schemas.example/v1/"
# A divergence reason that starts with this is a limit of the host; any other reason is a bug still to fix.
LIMIT = "Documented limit"
SCHEMA_DIR = Path(__file__).resolve().parent.parent / "schema"


@functools.cache
def repo_validator(schema_file: str):
    """A validator for one of the repository's real schema files."""
    schemas = load_schemas(SCHEMA_DIR)
    return validator(schemas, load_registry(schemas), schema_file)


def schema(name: str, body: dict) -> dict:
    return {"$schema": "https://json-schema.org/draft/2020-12/schema", "$id": f"{BASE}{name}.json", **body}


def ping() -> dict:
    return schema(
        "ping",
        {
            "type": "object",
            "properties": {"type": {"const": "ping"}, "id": {"type": "string"}},
            "required": ["type", "id"],
            "additionalProperties": False,
        },
    )


def valid_ping() -> dict:
    return {"command-ping.json": {"type": "ping", "id": "p1"}}


def missing_id() -> dict:
    return {"command-ping-missing-id.json": {"type": "ping"}}


@pytest.fixture
def make_root(tmp_path):
    def build(schemas=None, valid=None, invalid=None, expected=None) -> Path:
        files = {
            "command": schema("command", {"oneOf": [{"$ref": "ping.json"}]}),
            "message": schema("message", {"type": "object"}),
            "ping": ping(),
            **(schemas or {}),
        }
        for name, body in files.items():
            write(tmp_path / "schema" / f"{name}.json", body)
        for folder, examples in (("valid", valid), ("invalid", invalid)):
            (tmp_path / "examples" / folder).mkdir(parents=True, exist_ok=True)
            for name, body in (examples or {}).items():
                write(tmp_path / "examples" / folder / name, body)
        if expected is not None:
            write(tmp_path / "examples" / "invalid" / "expected.json", expected)
        return tmp_path

    return build


def write(path: Path, body: dict) -> None:
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_text(json.dumps(body))


def load_python(source: str):
    import sys
    import types

    module = types.ModuleType("generated_protocol")
    sys.modules[module.__name__] = module
    exec(compile(source, "generated_protocol.py", "exec"), module.__dict__)
    return module


@contextmanager
def schema_error(kind: str, location: str, message: str | None = None):
    """Expect a SchemaError of this kind at this location ("" when the error has none). The message is checked only when given."""
    with pytest.raises(SchemaError) as caught:
        yield
    assert (caught.value.kind, caught.value.location) == (kind, location)
    if message is not None:
        assert message in str(caught.value)


def holder(ref: dict) -> dict:
    return schema(
        "holder", {"type": "object", "properties": {"type": {"const": "holder"}, "part": ref}, "required": ["type", "part"]}
    )


def loose() -> dict:
    return schema("loose", {"type": "object", "properties": {"note": {"type": "string"}}})
