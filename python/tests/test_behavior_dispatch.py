from behavior import Case, cases, replay

from eyepop._core.dispatch import Call, Notice, Registration, dispatch


def problem(case: Case) -> str | None:
    registrations = [Registration(handler["id"], handler["on"]) for handler in case["handlers"]]
    notices = [Notice(n.get("message") or n["event"], n.get("run")) for n in case["notices"]]
    want = [Call(call["handler"], call.get("run")) for call in case["calls"]]

    got = [call for notice in notices for call in dispatch(registrations, notice)]

    return None if got == want else f"called {got}, want {want}"


@cases("dispatch.json")
def test_a_dispatch_case_calls_its_stated_handlers(case: Case):
    replay(case, problem)
