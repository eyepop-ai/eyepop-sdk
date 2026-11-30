import json
from pathlib import Path

import pytest
from jsonschema import Draft202012Validator

ROOT = Path(__file__).parent.parent
EXAMPLES = ROOT / "examples"
SCHEMA = json.loads((EXAMPLES / "behavior.schema.json").read_text())
# The $defs that are parts of a fixture file, not a file of their own.
SHARED = {"diverges"}
FIXTURES = [name for name in SCHEMA["$defs"] if name not in SHARED]
# A reason that starts with this is a limit of the host; any other reason is a divergence still to fix.
LIMIT = "Documented limit"
# The languages that replay the fixtures, and the files that do. A language adds itself when it has a core.
REPLAYS = {
    "csharp": [
        "cs/tests/EyePop.Tests/BehaviorRetryAfterTests.cs",
        "cs/tests/EyePop.Tests/BehaviorBackoffTests.cs",
    ],
}


def load(fixture):
    return json.loads((EXAMPLES / f"{fixture}.json").read_text())


@pytest.mark.parametrize("fixture", FIXTURES)
def test_a_fixture_file_follows_its_schema(fixture):
    validator = Draft202012Validator({**SCHEMA, "$ref": f"#/$defs/{fixture}"})

    assert [f"{list(e.path)}: {e.message}" for e in validator.iter_errors(load(fixture))] == []


@pytest.mark.parametrize("fixture", FIXTURES)
def test_a_case_name_is_unique_within_its_file(fixture):
    names = [case["name"] for case in load(fixture)]

    assert sorted(name for name in set(names) if names.count(name) > 1) == []


@pytest.mark.parametrize("fixture", FIXTURES)
def test_a_random_value_is_a_multiple_of_one_eighth_so_every_language_computes_it_exactly(fixture):
    assert [c["name"] for c in load(fixture) if "random" in c and (c["random"] * 8) % 1 != 0] == []


@pytest.mark.parametrize("language", sorted(REPLAYS))
def test_a_language_replays_every_fixture_file(language):
    files = [ROOT.parent / path for path in REPLAYS[language]]
    text = "".join(path.read_text() for path in files if path.exists())

    assert [str(path) for path in files if not path.exists()] == []
    assert [fixture for fixture in FIXTURES if f"{fixture}.json" not in text] == []

