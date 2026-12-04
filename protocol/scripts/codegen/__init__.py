import json
from collections.abc import Mapping, Sequence
from pathlib import Path
from types import ModuleType

from .model import SchemaError, parse
from . import csharp, go, python, rust, typescript

ROOTS = ("command", "message")


EMITTERS = {"python": python, "rust": rust, "go": go, "csharp": csharp, "node": typescript}


def generate(
    schemas: Mapping[str, dict], roots: Sequence[str], public: Sequence[str] | None, emitters: Mapping[str, ModuleType] = EMITTERS
) -> dict[str, str]:
    model = parse(schemas, roots, {language: emitter.NAMING for language, emitter in emitters.items()}, public)
    # An emitter's FEATURES lists the model features it implements. A feature it does not declare would be dropped without a sign,
    # so no emitter runs until every one declares what is in use.
    gaps = [
        f"emitter {language!r} does not implement: {', '.join(sorted(model.features - emitter.FEATURES))}"
        for language, emitter in emitters.items()
        if model.features - emitter.FEATURES
    ]
    if gaps:
        raise SchemaError("missing_feature", "; ".join(gaps))
    return {language: emitter.emit(model) for language, emitter in emitters.items()}


def load_schemas(directory: Path) -> dict[str, dict]:
    schemas = {}
    for path in sorted(directory.glob("*.json")):
        try:
            schemas[path.stem] = json.loads(path.read_text(encoding="utf-8"))
        except (ValueError, OSError) as error:
            raise SchemaError("unreadable", str(error), path.name) from error
    return schemas
