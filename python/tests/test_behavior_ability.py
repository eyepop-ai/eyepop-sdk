import pytest
from behavior import Case, cases, replay

from eyepop._core.ability import ability_name
from eyepop._core.errors import EyePopError


def outcome(name: str) -> Case:
    try:
        ability, ability_uuid = ability_name(name)
    except EyePopError as refused:
        return {"error": {"kind": refused.info.kind}}
    sent = {"ability": ability, "abilityUuid": ability_uuid}
    return {"sends": {key: text for key, text in sent.items() if text is not None}}


def problem(case: Case) -> str | None:
    got = outcome(case["value"])
    want = {key: case[key] for key in ("sends", "error") if key in case}
    return None if got == want else f"gives {got}, want {want}"


@cases("ability.json")
def test_an_ability_case_has_its_stated_outcome(case: Case):
    replay(case, problem)


def test_a_refused_name_is_told_to_add_a_tag():
    with pytest.raises(EyePopError, match="add one, such as eyepop.person:latest"):
        ability_name("eyepop.person")
