from typing import assert_never

from behavior import Case, cases, cause_of, failure_of, in_ms, replay

from eyepop._core.supervision import (
    Circumstances,
    NewTokenReason,
    PopStopped,
    RestIdle,
    Retry,
    RetryWithNewToken,
    Terminal,
    Verdict,
    classify,
)

# An absent flag is false and an absent value is null.
NO_RETRY = {"floorMs": None, "immediate": False, "forceExchange": False, "upgradeRetry": False}


def described(verdict: Verdict) -> Case:
    match verdict:
        case Retry(cause, floor):
            wait = None if floor is None else in_ms(floor)
            return {**NO_RETRY, "kind": "retry", "cause": cause_of(cause), "floorMs": wait}
        case RetryWithNewToken(cause, reason):
            return {
                **NO_RETRY,
                "kind": "retry",
                "cause": cause_of(cause),
                "immediate": True,
                "forceExchange": True,
                "upgradeRetry": reason is NewTokenReason.UPGRADE_REFUSED,
            }
        case Terminal(cause):
            return {**NO_RETRY, "kind": "terminal", "cause": cause_of(cause)}
        case PopStopped(cause):
            return {**NO_RETRY, "kind": "popStopped", "cause": cause_of(cause)}
        case RestIdle():
            return {**NO_RETRY, "kind": "idle"}
        case _:
            assert_never(verdict)


def problem(case: Case) -> str | None:
    facts = case.get("facts", {})
    circumstances = Circumstances(
        pop_pending=facts.get("popPending", False),
        upgrade_retried=facts.get("upgradeRetried", False),
        has_work=facts.get("hasWork", False),
    )
    got = described(classify(failure_of(case["failure"]), circumstances))
    want = {**NO_RETRY, **case["verdict"]}
    return None if got == want else f"verdict is {got}, want {want}"


@cases("classify.json")
def test_a_classify_case_has_its_stated_verdict(case: Case):
    replay(case, problem)
