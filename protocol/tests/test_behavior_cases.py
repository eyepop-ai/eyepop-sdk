import json
import re
from pathlib import Path

import pytest
from conftest import LIMIT, repo_validator
from jsonschema import Draft202012Validator

ROOT = Path(__file__).parent.parent
EXAMPLES = ROOT / "examples"
SCHEMA = json.loads((EXAMPLES / "behavior.schema.json").read_text(encoding="utf-8"))
# The files of examples/ that are not behaviour fixtures. Any other top-level *.json there is one and must be in $defs.
NON_BEHAVIOUR = {"decoding", "uploadFrames", "behavior.schema"}
# The $defs that are parts of a fixture file, not a file of their own.
SHARED = {"diverges", "cause", "failure", "failureRow", "step", "timer", "noticeType"}
FIXTURES = [name for name in SCHEMA["$defs"] if name not in SHARED]
# The kinds of output whose order the core guarantees, the only ones a scenario may mark ordered. A send is always ordered.
ORDERED_KINDS = {"accept", "closeSocket", "connect", "startTimer", "deliver", "closeRun", "goIdle"}
# The two forms of an account uuid the contract names; a case that builds a config gives only these, in either case of hex digit.
UUID_FORM = re.compile(r"^([0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}|[0-9a-fA-F]{32})$")
# The languages that replay the fixtures, and the file that replays each fixture.
REPLAYS = {
    "csharp": {
        "retryAfter": "cs/tests/EyePop.Tests/BehaviorRetryAfterTests.cs",
        "backoff": "cs/tests/EyePop.Tests/BehaviorBackoffTests.cs",
        "config": "cs/tests/EyePop.Tests/BehaviorConfigTests.cs",
        "classify": "cs/tests/EyePop.Tests/BehaviorClassifyTests.cs",
        "scenarios": "cs/tests/EyePop.Tests/BehaviorScenarioTests.cs",
        "dispatch": "cs/tests/EyePop.Tests/BehaviorDispatchTests.cs",
        "ability": "cs/tests/EyePop.Tests/BehaviorAbilityTests.cs",
    },
    "python": {
        "retryAfter": "python/tests/test_behavior_retry_after.py",
        "backoff": "python/tests/test_behavior_backoff.py",
        "config": "python/tests/test_behavior_config.py",
        "classify": "python/tests/test_behavior_classify.py",
        "scenarios": "python/tests/test_behavior_scenarios.py",
        "dispatch": "python/tests/test_behavior_dispatch.py",
        "ability": "python/tests/test_behavior_ability.py",
    },
    "node": {
        "retryAfter": "node/packages/pipeline/test/core/behavior-retry-after.test.ts",
        "backoff": "node/packages/pipeline/test/core/behavior-backoff.test.ts",
        "config": "node/packages/pipeline/test/core/behavior-config.test.ts",
        "classify": "node/packages/pipeline/test/core/behavior-classify.test.ts",
        "scenarios": "node/packages/pipeline/test/core/behavior-scenarios.test.ts",
        "dispatch": "node/packages/pipeline/test/core/behavior-dispatch.test.ts",
        "ability": "node/packages/pipeline/test/core/behavior-ability.test.ts",
    },
    "go": {
        "retryAfter": "go/behavior_retry_after_test.go",
        "backoff": "go/behavior_backoff_test.go",
        "config": "go/behavior_config_test.go",
        "classify": "go/behavior_classify_test.go",
        "scenarios": "go/behavior_scenarios_test.go",
        "dispatch": "go/behavior_dispatch_test.go",
        "ability": "go/behavior_ability_test.go",
    },
    "rust": {
        "retryAfter": "rust/crates/eyepop/src/engine/tests/behavior_retry_after.rs",
        "backoff": "rust/crates/eyepop/src/engine/tests/behavior_backoff.rs",
        "config": "rust/crates/eyepop/src/engine/tests/behavior_config.rs",
        "classify": "rust/crates/eyepop/src/engine/tests/behavior_classify.rs",
        "scenarios": "rust/crates/eyepop/src/engine/tests/behavior_scenarios.rs",
        "dispatch": "rust/crates/eyepop/src/engine/tests/behavior_dispatch.rs",
        "ability": "rust/crates/eyepop/src/engine/tests/behavior_ability.rs",
    },
}
LOAD_CALL = {
    "csharp": 'BehaviorFixtures.Names("{file}")',
    "python": '@cases("{file}")',
    "node": "loadFixture('{file}')",
    "go": 'replayFixture(t, "{file}", ',
    "rust": 'fixtures::load("{file}")',
}
# Line and block comments, which a language's replay must not satisfy its load call with.
COMMENT = re.compile(r"//[^\n]*|/\*.*?\*/", re.DOTALL)
PYTHON_COMMENT = re.compile(r"#[^\n]*")


def supervision_rows():
    """The ids of the failure table's rows, listed in the fixture schema; the schema also rejects a case that names an id not listed."""
    return [row["const"] for row in SCHEMA["$defs"]["failureRow"]["oneOf"]]


def load(fixture):
    return json.loads((EXAMPLES / f"{fixture}.json").read_text(encoding="utf-8"))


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
    comment = PYTHON_COMMENT if language == "python" else COMMENT
    missing = [str(ROOT.parent / path) for path in files.values() if not (ROOT.parent / path).exists()]
    assert missing == []
    assert sorted(set(files) - set(FIXTURES)) == []
    unloaded = [
        fixture
        for fixture in FIXTURES
        if fixture not in files
        or LOAD_CALL[language].format(file=f"{fixture}.json") not in comment.sub("", (ROOT.parent / files[fixture]).read_text(encoding="utf-8"))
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
    """Each row id of the failure table, with the cases and scenarios that name it."""
    named = {}
    for case in load("classify"):
        named.setdefault(case["row"], []).append(case)
    for scenario in load("scenarios"):
        rows = {scenario["row"]} if "row" in scenario else set()
        rows |= {step["row"] for step in scenario["steps"] if "row" in step}
        for row in rows:
            named.setdefault(row, []).append(scenario)
    return named


def test_the_row_ids_are_unique():
    ids = supervision_rows()

    assert len(ids) == len(set(ids))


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


def chain_of(by_name, scenario):
    """The scenario after the ones it continues, earliest first. A name it has met stops the walk, so a cycle cannot loop."""
    chain, seen = [scenario], {scenario["name"]}
    while chain[0].get("after") in by_name and chain[0]["after"] not in seen:
        chain.insert(0, by_name[chain[0]["after"]])
        seen.add(chain[0]["name"])
    return chain


def test_a_scenario_continues_an_earlier_one_and_one_chain_has_settings_once_and_no_diverges_on_a_parent():
    scenarios = load("scenarios")
    by_name = {s["name"]: s for s in scenarios}
    names = [s["name"] for s in scenarios]
    parents = {s["after"] for s in scenarios if "after" in s}
    problems = []
    for index, scenario in enumerate(scenarios):
        if "after" in scenario and scenario["after"] not in names[:index]:
            problems.append(f"{scenario['name']}: after names no strictly earlier scenario")
        elif sum("settings" in s for s in chain_of(by_name, scenario)) > 1:
            problems.append(f"{scenario['name']}: its chain states settings more than once")
        if "diverges" in scenario and scenario["name"] in parents:
            problems.append(f"{scenario['name']}: diverges, and another scenario continues it")

    assert problems == []


def chain_steps(scenarios, scenario):
    """The steps of a scenario, after those of the scenarios it continues."""
    return [step for s in chain_of(scenarios, scenario) for step in s["steps"]]


def test_time_never_goes_back_in_a_chain_of_scenarios():
    scenarios = {s["name"]: s for s in load("scenarios")}

    def times(scenario):
        return [step["atMs"] for step in chain_steps(scenarios, scenario) if "atMs" in step]

    assert [name for name, s in scenarios.items() if times(s) != sorted(times(s))] == []


def test_a_timer_elapses_once_while_armed_and_a_stale_elapse_is_of_a_timer_that_is_not_armed_and_does_nothing():
    scenarios = {s["name"]: s for s in load("scenarios")}
    problems = []
    for name, scenario in scenarios.items():
        armed, ever = set(), set()
        for number, step in enumerate(chain_steps(scenarios, scenario), 1):
            if step["in"]["kind"] == "elapsed":
                timer = step["in"]["timer"]
                if step["in"].get("stale"):
                    if timer in armed or timer not in ever:
                        problems.append(f"{name}: step {number} is a stale elapse of {timer}, which is {'armed' if timer in armed else 'never armed'}")
                    if step["out"]:
                        problems.append(f"{name}: step {number} is a stale elapse and has outputs")
                elif timer not in armed:
                    problems.append(f"{name}: step {number} elapses {timer}, which is not armed")
                armed.discard(timer)
            started = {out["timer"] for out in step["out"] if out["kind"] == "startTimer"}
            cancelled = {out["timer"] for out in step["out"] if out["kind"] == "cancelTimer"}
            # A timer armed and cancelled in the same step has no name the replay can elapse, unless it was armed before and is armed again.
            started -= cancelled - armed
            armed = (armed - cancelled) | started
            ever |= started

    assert problems == []


def test_a_message_a_scenario_feeds_in_follows_the_message_schema_so_a_malformed_one_cannot_pass_a_step_vacuously():
    check = repo_validator("message.json")
    given = [(s["name"], step["in"]["message"]) for s in load("scenarios") for step in s["steps"] if step["in"]["kind"] == "message"]

    assert [(name, e.message) for name, message in given for e in check.iter_errors(message)] == []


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


def test_a_scenario_marks_ordered_only_an_output_whose_order_the_contract_states():
    marked = [(s["name"], o["kind"]) for s in load("scenarios") for step in s["steps"] for o in step["out"] if o.get("ordered")]

    assert [(name, kind) for name, kind in marked if kind not in ORDERED_KINDS] == []
