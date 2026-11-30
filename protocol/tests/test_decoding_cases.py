import json
import re
from decimal import Decimal
from pathlib import Path

import pytest

from codegen import EMITTERS, ROOTS
from codegen.model import WIRE_RULES
from generate import TARGETS
from validate import UNIONS, load_registry, validator

ROOT = Path(__file__).parent.parent
EXAMPLES = ROOT / "examples"
CASES = json.loads((EXAMPLES / "decoding.json").read_text())
FILE_CASES = [case for case in CASES if "file" in case]
TEXT_CASES = [case for case in CASES if "text" in case]
KEYS = {"name", "file", "union", "text", "variant", "unchanged", "keeps", "reason", "diverges", "rule"}


def test_every_language_with_a_target_has_an_emitter():
    assert set(TARGETS) == set(EMITTERS)


def test_every_example_file_has_exactly_one_decoding_case():
    files = sorted(
        f"{path.parent.name}/{path.name}"
        for folder in ("valid", "invalid")
        for path in (EXAMPLES / folder).glob("*.json")
        if path.name != "expected.json"
    )

    assert sorted(case["file"] for case in FILE_CASES) == files


@pytest.mark.parametrize("case", CASES, ids=lambda c: c.get("file") or c["name"])
def test_a_decoding_case_is_well_formed(case):
    assert ("file" in case) != ("text" in case)
    assert ("file" in case) != ("name" in case)
    assert set(case) <= KEYS
    assert all(isinstance(case[key], str) and case[key] for key in KEYS - {"unchanged", "diverges"} if key in case)
    assert case["union"] in ROOTS
    assert isinstance(case["unchanged"], bool)
    assert "rule" not in case or case["rule"] in WIRE_RULES
    if "diverges" in case:
        diverges = case["diverges"]
        assert isinstance(diverges, dict) and diverges and set(diverges) <= set(TARGETS)
        assert all(isinstance(reason, str) and reason for reason in diverges.values())


# A case cannot tell a wrong length unit apart (every schema minLength is 1), so each SDK's own unit test of
# code-point counting covers `length`. The test names are checked, so the exemption cannot rot.
EXEMPT = {"length"}
LENGTH_TESTS = {
    "python/tests/test_protocol.py": "def test_a_string_length_counts_code_points(",
    "go/protocol_examples_test.go": "func TestAStringLengthCountsCodePoints(",
    "rust/crates/eyepop/src/lib.rs": "fn a_string_length_counts_code_points(",
    "cs/tests/EyePop.Tests/ProtocolDecodingTests.cs": "public void A_string_length_counts_code_points(",
}
# A marker that starts with this is a limit of the host JSON parser; any other reason is a divergence still to fix.
LIMIT = "Documented limit"


def test_each_sdk_still_tests_code_point_counting():
    assert [path for path, test in LENGTH_TESTS.items() if test not in (ROOT.parent / path).read_text()] == []


def test_every_case_rule_is_a_wire_rule():
    assert {case["rule"] for case in CASES if "rule" in case} <= set(WIRE_RULES)


@pytest.mark.parametrize("language", sorted(TARGETS))
def test_a_language_replays_every_wire_rule_live_or_documents_the_host_limit(language):
    uncovered = []
    for rule in set(WIRE_RULES) - EXEMPT:
        markers = [case.get("diverges", {}).get(language) for case in CASES if case.get("rule") == rule]
        limits = markers and all(reason is not None and reason.startswith(LIMIT) for reason in markers)
        if None in markers or limits:
            continue
        uncovered.append(rule)

    assert sorted(uncovered) == []


def test_the_readme_lists_every_wire_rule():
    readme = (ROOT / "README.md").read_text()
    listed = re.search(r"one of the `WIRE_RULES` keys \(([^)]*)\)", readme)

    assert listed and re.findall(r"`([^`]+)`", listed.group(1)) == list(WIRE_RULES)


@pytest.mark.parametrize("case", FILE_CASES, ids=lambda c: c["file"])
def test_a_file_case_is_checked_against_the_union_its_name_starts_with(case):
    assert Path(case["file"]).name.split("-")[0] == case["union"]


@pytest.mark.parametrize("case", [c for c in FILE_CASES if c["file"].startswith("valid/")], ids=lambda c: c["file"])
def test_a_valid_example_decodes_to_its_variant_and_encodes_back_unchanged(case):
    data = json.loads((EXAMPLES / case["file"]).read_text())

    assert (case["variant"], case["unchanged"]) == (data["type"], True)


@pytest.mark.parametrize("case", [c for c in FILE_CASES if c["file"].startswith("invalid/")], ids=lambda c: c["file"])
def test_an_invalid_example_a_decoder_accepts_says_why(case):
    assert case["variant"] == "Unknown" or case.get("reason")


def exact(token: str):
    value = Decimal(token)
    if value != value.to_integral_value():
        return value
    sign, digits, exponent = value.as_tuple()
    whole = int("".join(map(str, digits)))
    whole = whole * 10**exponent if exponent >= 0 else whole // 10**-exponent
    return -whole if sign else whole


@pytest.mark.parametrize("case", TEXT_CASES, ids=lambda c: c["name"])
def test_a_text_case_matches_the_schema_unless_it_says_why(case):
    instance = json.loads(case["text"], parse_float=exact)

    valid = validator(ROOT, load_registry(ROOT), UNIONS[case["union"]]).is_valid(instance)

    if case["variant"] == "Unknown":
        assert not valid or "reason" in case
    else:
        assert valid or "reason" in case
