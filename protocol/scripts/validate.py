import json
import sys
from pathlib import Path
from types import MappingProxyType
from typing import Mapping, NamedTuple

from jsonschema import Draft202012Validator
from jsonschema.exceptions import SchemaError, best_match
from referencing import Registry, Resource
from referencing.jsonschema import DRAFT202012

from codegen import ROOTS, load_schemas
from codegen import SchemaError as UnreadableSchema

ROOT = Path(__file__).resolve().parent.parent
UNIONS = MappingProxyType({root: f"{root}.json" for root in ROOTS})
# A public union lists only variants of the union it is a view of, or messages the SDK makes.
SUBSETS = MappingProxyType({"runMessage": "message"})
# Messages the SDK makes and the server never sends. They are in no union, so `message` rejects them. Their examples
# are in `examples/sdk`, and a file name starts with the key.
SDK_MESSAGES = MappingProxyType({"reconnecting": "reconnectingMessage.json", "reconnected": "reconnectedMessage.json", "queued": "queuedMessage.json", "retrying": "retryingMessage.json"})
# Events the SDK makes. Like its messages they are in no union and have examples in `examples/sdk`, but a Run never delivers them.
SDK_EVENTS = MappingProxyType({"opened": "openedEvent.json", "closed": "closedEvent.json", "failed": "failedEvent.json"})
EXPECTED = "expected.json"


class Failure(NamedTuple):
    example: str
    kind: str


Schemas = Mapping[str, dict]


def load_registry(schemas: Schemas) -> Registry:
    registry = Registry()
    for document in schemas.values():
        registry = registry.with_resource(document["$id"], Resource.from_contents(document, DRAFT202012))
    return registry


def validator(schemas: Schemas, registry: Registry, schema_file: str) -> Draft202012Validator:
    return Draft202012Validator(schemas[Path(schema_file).stem], registry=registry)


def rejection(schemas: Schemas, registry: Registry, union: str, instance: object) -> tuple[str, str]:
    # A variant's file is not always named for its tag: the prediction message lives in predictionMessage.json.
    tag = instance.get("type") if isinstance(instance, dict) else None
    schema_file = next((f"{name}.json" for name in members(schemas, union) if tag and const_type(schemas, name) == tag), union)
    error = best_match(validator(schemas, registry, schema_file).iter_errors(instance))
    if error is None:
        error = best_match(validator(schemas, registry, union).iter_errors(instance))
    path = "".join(f"/{part}" for part in error.absolute_path)
    return path, error.validator


def members(schemas: Schemas, union: str) -> list[str]:
    return [Path(branch["$ref"]).stem for branch in schemas[Path(union).stem].get("oneOf", [])]


def const_type(schemas: Schemas, name: str) -> str | None:
    if name not in schemas:
        return None
    return schemas[name].get("properties", {}).get("type", {}).get("const")


def refs(node: object) -> list[str]:
    if isinstance(node, dict):
        own = [Path(node["$ref"]).stem] if isinstance(node.get("$ref"), str) else []
        return own + [name for child in node.values() for name in refs(child)]
    if isinstance(node, list):
        return [name for child in node for name in refs(child)]
    return []


def reachable(schemas: Schemas, unions: Mapping[str, str]) -> set[str]:
    seen: set[str] = set()
    pending = [Path(union).stem for union in unions.values()]
    while pending:
        name = pending.pop()
        if name in seen or name not in schemas:
            continue
        seen.add(name)
        pending.extend(refs(schemas[name]))
    return seen


def is_schema(document: dict) -> bool:
    try:
        Draft202012Validator.check_schema(document)
    except SchemaError:
        return False
    return True


def check_examples(root: Path, schemas: Schemas, base: Path, kinds: Mapping[str, str], registry: Registry) -> tuple[int, list[Failure]]:
    manifest = base / "invalid" / EXPECTED
    expected = json.loads(manifest.read_text(encoding="utf-8")) if manifest.exists() else {}
    label = base.relative_to(root / "examples")
    failures = []
    count = 0
    for accepted, folder in ((True, "valid"), (False, "invalid")):
        for example in sorted((base / folder).glob("*.json")):
            if example.name == EXPECTED:
                continue
            count += 1
            name = str(label / folder / example.name)
            union = kinds.get(example.name.split("-", 1)[0])
            if union is None:
                failures.append(Failure(name, "unknown_kind"))
                continue
            if Path(union).stem not in schemas:
                failures.append(Failure(name, "missing_schema"))
                continue
            instance = json.loads(example.read_text(encoding="utf-8"))
            if validator(schemas, registry, union).is_valid(instance) != accepted:
                failures.append(Failure(name, "rejected" if accepted else "accepted"))
            elif not accepted and example.name not in expected:
                failures.append(Failure(name, "no_expectation"))
            elif not accepted:
                path, keyword = rejection(schemas, registry, union, instance)
                if expected[example.name] != {"path": path, "keyword": keyword}:
                    failures.append(Failure(name, "wrong_rule"))
    for name in sorted(expected):
        if not (base / "invalid" / name).exists():
            failures.append(Failure(str(label / "invalid" / name), "stale_expectation"))
    return count, failures


def check(
    root: Path,
    unions: Mapping[str, str] = UNIONS,
    subsets: Mapping[str, str] = SUBSETS,
    sdk: Mapping[str, str] = SDK_MESSAGES,
    events: Mapping[str, str] = SDK_EVENTS,
) -> list[Failure]:
    try:
        schemas = load_schemas(root / "schema")
    except UnreadableSchema as error:
        return [Failure(f"schema/{error.location}", "unreadable_schema")]
    listed = [name for union in unions.values() for name in members(schemas, union)]
    missing = [name for name in listed if name not in schemas]
    if missing:
        return [Failure(f"schema/{name}.json", "missing_variant") for name in missing]
    broken = [name for name, document in schemas.items() if not is_schema(document)]
    if broken:
        return [Failure(f"schema/{name}.json", "invalid_schema") for name in broken]
    outside = [
        (name, whole)
        for sub, whole in subsets.items()
        if sub in schemas
        for name in members(schemas, sub)
        if name not in members(schemas, whole) + [Path(file).stem for file in sdk.values()]
    ]
    if outside:
        return [Failure(f"schema/{name}.json", f"not_in_{whole}") for name, whole in outside]
    registry = load_registry(schemas)
    failures = [
        Failure(f"schema/{name}.json", "in_two_unions") for name in sorted(set(listed)) if listed.count(name) > 1
    ]
    seen = reachable(schemas, {**unions, **sdk, **events})
    failures += [
        Failure(f"schema/{name}.json", "unreachable")
        for name in schemas
        if const_type(schemas, name) is not None and name not in seen
    ]
    count = 0
    for base, kinds in ((root / "examples", unions), (root / "examples" / "sdk", {**sdk, **events})):
        found, wrong = check_examples(root, schemas, base, kinds, registry)
        count += found
        failures += wrong
    if count == 0:
        failures.append(Failure("", "no_examples"))
    return failures


def main() -> int:
    failures = check(ROOT, UNIONS)
    for failure in failures:
        print(f"{failure.example}: {failure.kind}", file=sys.stderr)
    print(f"{'FAILED' if failures else 'ok'}: {len(failures)} failure(s)")
    return 1 if failures else 0


if __name__ == "__main__":
    sys.exit(main())
