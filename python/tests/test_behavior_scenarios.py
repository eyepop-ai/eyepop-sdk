from typing import Any

import pytest
from behavior import Case, cases, replay
from scenarios import out_matches, problem

from eyepop._core.inputs import Input
from eyepop._core.machine import step
from eyepop._core.moment import Moment
from eyepop._core.outputs import Output
from eyepop._core.state import State


@cases("scenarios.json")
def test_a_scenario_has_its_stated_outputs_and_state_at_every_step(case: Case):
    replay(case, problem)


@cases("scenarios.json")
def test_a_step_repeats_itself_and_leaves_the_state_it_was_given_unchanged(case: Case):
    def checked(state: State, incoming: Input, moment: Moment) -> tuple[State, tuple[Output, ...]]:
        before = repr(state)
        first = step(state, incoming, moment)
        assert repr(state) == before
        assert step(state, incoming, moment) == first
        return first

    problem(case, checked)


ISSUED, SEND = {"kind": "issued"}, {"kind": "send"}
NO_CAUSE = {"kind": "goIdle", "cause": None}


@pytest.mark.parametrize(
    "want, got, matched",
    [
        pytest.param(
            [ISSUED, {**ISSUED, "id": "1"}],
            [{**ISSUED, "id": "1"}, {**ISSUED, "id": "2"}],
            True,
            id="a less specific item leaves an output to the one that needs it",
        ),
        pytest.param(
            [ISSUED], [ISSUED, {"kind": "closeSocket"}], False, id="an output no item names"
        ),
        pytest.param(
            [{"kind": "accept", "ordered": True}, SEND],
            [SEND, {"kind": "accept"}],
            False,
            id="an ordered item and a send out of order",
        ),
        pytest.param([ISSUED, SEND], [SEND, ISSUED], True, id="an item without order anywhere"),
        pytest.param([NO_CAUSE], [{"kind": "goIdle"}], True, id="null for an absent key"),
        pytest.param(
            [NO_CAUSE],
            [{"kind": "goIdle", "cause": {"kind": "closed"}}],
            False,
            id="null for a value",
        ),
        pytest.param(
            [{"kind": "connect", "epoch": 1}],
            [{"kind": "connect", "epoch": True}],
            False,
            id="a number for a flag",
        ),
    ],
)
def test_the_matcher_accepts_and_refuses_what_its_rules_say(
    want: list[dict[str, Any]], got: list[dict[str, Any]], matched: bool
):
    assert out_matches(want, got) is matched
