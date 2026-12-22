import pytest
from behavior import replay


def test_a_case_that_holds_but_is_marked_as_a_divergence_fails_its_replay():
    marked = {"name": "marked", "diverges": {"python": "Documented limit: none"}}

    with pytest.raises(AssertionError, match="remove it"):
        replay(marked, lambda case: None)


def test_a_case_marked_for_another_language_only_must_hold():
    marked = {"name": "marked", "diverges": {"rust": "Documented limit: none"}}

    with pytest.raises(AssertionError, match="wrong"):
        replay(marked, lambda case: "wrong")
