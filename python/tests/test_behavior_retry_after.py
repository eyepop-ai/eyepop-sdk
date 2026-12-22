from datetime import UTC, datetime
from time import process_time

import pytest
from behavior import Case, cases, in_ms, replay

from eyepop._core.backoff import backoff
from eyepop._core.retry_after import LONGEST, parse_retry_after
from eyepop._core.settings import Settings

NOW = datetime(2026, 1, 1, tzinfo=UTC)


def problem(case: Case) -> str | None:
    delay = parse_retry_after(case["value"], datetime.fromisoformat(case["now"]))
    got = None if delay is None else in_ms(delay)
    return None if got == case["delayMs"] else f"parsed to {got} ms, want {case['delayMs']}"


@cases("retryAfter.json")
def test_a_retry_after_case_has_its_stated_delay(case: Case):
    replay(case, problem)


@pytest.mark.parametrize("digits", ["9" * 17, "9" * 30, "9" * 5000])
def test_seconds_past_the_range_of_a_duration_are_the_longest_wait(digits: str):
    assert parse_retry_after(digits, NOW) == LONGEST


def test_the_longest_wait_still_backs_off_to_the_cap():
    assert backoff(0, 0.0, Settings(), floor=LONGEST) == Settings().cap_delay


def test_leading_zeros_do_not_count_towards_the_range():
    delay = parse_retry_after("0" * 5000 + "7", NOW)

    assert delay is not None and in_ms(delay) == 7000


@pytest.mark.parametrize("digits", ["\u0663\u0660", "\u00b2"])
def test_digits_outside_ascii_are_no_hint(digits: str):
    assert parse_retry_after(digits, NOW) is None


@pytest.mark.parametrize("time", ["30 Feb 2026 00:00:00", "01 Jan 0000 00:00:00"])
def test_a_date_that_does_not_exist_is_no_hint(time: str):
    assert parse_retry_after(f"Mon, {time} GMT", NOW) is None


def test_a_long_value_that_is_no_number_is_read_in_linear_time():
    started = process_time()

    assert parse_retry_after("0" * 100_000 + "x", NOW) is None

    assert process_time() - started < 1
