from datetime import timedelta

from behavior import Case, cases, in_ms, ms, replay

from eyepop._core.backoff import FirstRetry, backoff
from eyepop._core.settings import Settings


def problem(case: Case) -> str | None:
    given = case.get("settings", {})
    defaults = Settings()
    settings = Settings(
        initial_delay=ms(given.get("initialMs", in_ms(defaults.initial_delay))),
        cap_delay=ms(given.get("capMs", in_ms(defaults.cap_delay))),
    )
    delay = backoff(
        case["attempt"],
        case["random"],
        settings,
        floor=ms(case["floorMs"]) if "floorMs" in case else None,
        first_retry=FirstRetry.AT_ONCE if case.get("immediate") else FirstRetry.WAITS,
    )
    return None if delay == ms(case["delayMs"]) else f"delayed {delay}, want {case['delayMs']} ms"


@cases("backoff.json")
def test_a_backoff_case_has_its_stated_delay(case: Case):
    replay(case, problem)


def test_doubling_a_long_initial_delay_does_not_overflow():
    settings = Settings(initial_delay=timedelta(days=1000), cap_delay=timedelta(days=2000))

    assert backoff(1000, 1.0, settings) == timedelta(days=2000)
