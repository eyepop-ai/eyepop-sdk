import json
import re
from pathlib import Path

import pytest
from jsonschema import Draft202012Validator

ROOT = Path(__file__).parent.parent
EXAMPLES = ROOT / "examples"
SCHEMA = json.loads((EXAMPLES / "behavior.schema.json").read_text())
# The files of examples/ that are not behaviour fixtures. Any other top-level *.json there is one and must be in $defs.
NON_BEHAVIOUR = {"decoding", "uploadFrames", "behavior.schema"}
# The $defs that are parts of a fixture file, not a file of their own.
SHARED = {"diverges", "cause", "failure", "step", "timer"}
FIXTURES = [name for name in SCHEMA["$defs"] if name not in SHARED]
# A reason that starts with this is a limit of the host; any other reason is a divergence still to fix.
LIMIT = "Documented limit"
# The two forms of an account uuid the contract names; a case that builds a config gives only these, in either case of hex digit.
UUID_FORM = re.compile(r"^([0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}|[0-9a-fA-F]{32})$")
# The languages that replay the fixtures, and the file that replays each fixture. A language adds itself when it has a core.
REPLAYS = {
    "csharp": {
        "retryAfter": "cs/tests/EyePop.Tests/BehaviorRetryAfterTests.cs",
        "backoff": "cs/tests/EyePop.Tests/BehaviorBackoffTests.cs",
        "config": "cs/tests/EyePop.Tests/BehaviorConfigTests.cs",
        "classify": "cs/tests/EyePop.Tests/BehaviorClassifyTests.cs",
        "scenarios": "cs/tests/EyePop.Tests/BehaviorScenarioTests.cs",
    },
}
# The call a language's replay makes to load a fixture file.
LOAD_CALL = {"csharp": 'BehaviorFixtures.Names("{file}")'}
# Line and block comments, which a language's replay must not satisfy its load call with.
COMMENT = re.compile(r"//[^\n]*|/\*.*?\*/", re.DOTALL)


def supervision_rows():
    """The first cell of each row of the failure table in the Supervision section of docs/sdk-interface.md."""
    section = (ROOT.parent / "docs" / "sdk-interface.md").read_text().split("\n## Supervision\n")[1].split("\n## ")[0]
    rows = [line.split("|")[1].strip() for line in section.splitlines() if line.startswith("|")]
    return [row for row in rows if row and not row.startswith("-") and row != "Failure"]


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
    given = [(c["name"], c["random"]) for c in load(fixture) if "random" in c]
    given += [(c["name"], step["random"]) for c in load(fixture) for step in c.get("steps", []) if "random" in step]

    assert [name for name, random in given if (random * 8) % 1 != 0] == []


@pytest.mark.parametrize("language", sorted(REPLAYS))
def test_a_language_replays_every_fixture_file_in_its_own_file(language):
    files = REPLAYS[language]
    missing = [str(ROOT.parent / path) for path in files.values() if not (ROOT.parent / path).exists()]
    assert missing == []
    assert sorted(set(files) - set(FIXTURES)) == []
    unloaded = [
        fixture
        for fixture in FIXTURES
        if fixture not in files
        or LOAD_CALL[language].format(file=f"{fixture}.json") not in COMMENT.sub("", (ROOT.parent / files[fixture]).read_text())
    ]

    assert unloaded == []


def test_every_behaviour_fixture_file_is_in_the_schema():
    files = {path.stem for path in EXAMPLES.glob("*.json")} - NON_BEHAVIOUR

    assert sorted(files - set(FIXTURES)) == []


def test_a_config_case_that_builds_a_config_gives_its_account_uuid_in_a_named_form():
    given = [
        (case["name"], uuid)
        for case in load("config")
        if "config" in case
        for uuid in (case["env"].get("EYEPOP_ACCOUNT_UUID"), case.get("args", {}).get("accountUuid"))
        if uuid and uuid.strip()
    ]

    assert [name for name, uuid in given if not UUID_FORM.match(uuid)] == []


def test_a_config_case_expects_its_account_uuid_as_32_lowercase_hex_digits():
    expected = [(c["name"], c["config"]["accountUuid"]) for c in load("config") if "accountUuid" in c.get("config", {})]

    assert [name for name, uuid in expected if not re.fullmatch(r"[0-9a-f]{32}", uuid)] == []


def named_rows():
    """Each row of the failure table, with the cases and scenarios that name it."""
    named = {}
    for case in load("classify"):
        named.setdefault(case["row"], []).append(case)
    for scenario in load("scenarios"):
        rows = {scenario["row"]} if "row" in scenario else set()
        rows |= {step["row"] for step in scenario["steps"] if "row" in step}
        for row in rows:
            named.setdefault(row, []).append(scenario)
    return named


def test_a_row_a_case_or_scenario_names_is_a_row_of_the_supervision_table():
    assert sorted(set(named_rows()) - set(supervision_rows())) == []


def test_every_row_of_the_supervision_table_is_named_by_a_classify_case_or_a_scenario():
    assert sorted(set(supervision_rows()) - set(named_rows())) == []


@pytest.mark.parametrize("language", sorted(REPLAYS))
def test_a_language_replays_each_supervision_row_live_or_documents_the_host_limit(language):
    uncovered = []
    for row, cases in named_rows().items():
        markers = [case.get("diverges", {}).get(language) for case in cases]
        if None not in markers and not all(reason.startswith(LIMIT) for reason in markers):
            uncovered.append(row)

    assert sorted(uncovered) == []


def test_a_scenario_continues_an_earlier_one_and_one_chain_has_settings_once_and_no_diverges_on_a_parent():
    scenarios = load("scenarios")
    by_name = {s["name"]: s for s in scenarios}
    names = [s["name"] for s in scenarios]
    parents = {s["after"] for s in scenarios if "after" in s}
    problems = []
    for index, scenario in enumerate(scenarios):
        if "after" in scenario and scenario["after"] not in names[:index]:
            problems.append(f"{scenario['name']}: after names no earlier scenario")
            continue
        chain = [scenario]
        while "after" in chain[0]:
            chain.insert(0, by_name[chain[0]["after"]])
        if sum("settings" in s for s in chain) > 1:
            problems.append(f"{scenario['name']}: its chain states settings more than once")
        if "diverges" in scenario and scenario["name"] in parents:
            problems.append(f"{scenario['name']}: diverges, and another scenario continues it")

    assert problems == []


def chain_steps(scenarios, scenario):
    """The steps of a scenario, after those of the scenarios it continues."""
    return (chain_steps(scenarios, scenarios[scenario["after"]]) if "after" in scenario else []) + scenario["steps"]


def test_time_never_goes_back_in_a_chain_of_scenarios():
    scenarios = {s["name"]: s for s in load("scenarios")}

    def times(scenario):
        return [step["atMs"] for step in chain_steps(scenarios, scenario) if "atMs" in step]

    assert [name for name, s in scenarios.items() if times(s) != sorted(times(s))] == []


def test_a_timer_elapses_only_while_an_earlier_step_has_armed_it_and_not_cancelled_it():
    scenarios = {s["name"]: s for s in load("scenarios")}
    problems = []
    for name, scenario in scenarios.items():
        armed = set()
        for step in chain_steps(scenarios, scenario):
            if step["in"]["kind"] == "elapsed" and step["in"]["timer"] not in armed:
                problems.append(f"{name}: elapses {step['in']['timer']}, which is not armed")
            for out in step["out"]:
                if out["kind"] == "startTimer":
                    armed.add(out["timer"])
                if out["kind"] == "cancelTimer":
                    armed.discard(out["timer"])

    assert problems == []


def test_a_scenario_issues_nothing_after_an_upload_source():
    scenarios = {s["name"]: s for s in load("scenarios")}
    problems = []
    for name, scenario in scenarios.items():
        uploaded = False
        for number, step in enumerate(chain_steps(scenarios, scenario), 1):
            issues = [o for o in step["out"] if o["kind"] == "issued" or o["kind"] == "send" and o.get("command", {}).get("type") in ("setPop", "quit")]
            if uploaded and issues:
                problems.append(f"{name}: step {number} issues an id after an upload source")
            uploaded = uploaded or "upload" in step["in"]

    assert problems == []
