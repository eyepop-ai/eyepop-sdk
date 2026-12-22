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


def test_a_less_specific_item_leaves_an_output_to_the_one_that_needs_it():
    want = [{"kind": "issued"}, {"kind": "issued", "id": "1"}]

    assert out_matches(want, [{"kind": "issued", "id": "1"}, {"kind": "issued", "id": "2"}])


def test_an_output_the_scenario_does_not_write_fails_the_step():
    assert not out_matches([{"kind": "issued"}], [{"kind": "issued"}, {"kind": "closeSocket"}])


def test_an_ordered_item_and_a_send_out_of_order_fail_the_step():
    want = [{"kind": "accept", "ordered": True}, {"kind": "send"}]

    assert not out_matches(want, [{"kind": "send"}, {"kind": "accept"}])


def test_an_item_without_order_matches_anywhere():
    assert out_matches(
        [{"kind": "issued"}, {"kind": "send"}], [{"kind": "send"}, {"kind": "issued"}]
    )


def test_a_null_matches_an_absent_key_but_no_value():
    assert out_matches([{"kind": "goIdle", "cause": None}], [{"kind": "goIdle"}])
    assert not out_matches([{"kind": "goIdle", "cause": None}], [{"kind": "goIdle", "cause": {}}])


def test_a_flag_does_not_match_a_number():
    assert not out_matches([{"kind": "connect", "epoch": 1}], [{"kind": "connect", "epoch": True}])
