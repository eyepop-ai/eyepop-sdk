from collections.abc import Callable
from datetime import timedelta
from typing import Literal

import pytest
from session import DROPPED, STREAM, Session, read_answer, read_failure, refusal, upload, url

from eyepop._core import inputs, outputs, timers, wire
from eyepop._core.errors import ErrorInfo, ErrorKind, EyePopError
from eyepop._core.settings import Settings
from eyepop._core.source import (
    Asset,
    Group,
    Mode,
    Source,
    SourceOptions,
    StreamContent,
    Upload,
    Url,
)
from eyepop._core.supervision import ExchangeFailed, UpgradeFailed
from eyepop.protocol import ComponentParams, EndMessage, RoiRectangle

BROKEN = OSError("disk gone")


def reading() -> tuple[Session, str, outputs.ReadUpload]:
    session = Session.opened()
    run = session.run(upload(STREAM))
    session.hear(wire.Send(run, 100))
    return session, run, session.one(outputs.ReadUpload)


def broken() -> tuple[Session, str]:
    session, run, read = reading()
    session.feed(read_failure(read, BROKEN))
    return session, run


def assert_stopped(session: Session, run: str, outcome: outputs.Outcome) -> None:
    ending = [o for o in session.out if isinstance(o, outputs.Deliver | outputs.CloseRun)]
    end = outputs.Deliver(run, EndMessage(run, "stopped"))
    assert [output for output in ending if output.run_id == run] == [
        end,
        outputs.CloseRun(run, outcome),
    ]


def test_the_options_of_a_source_reach_the_wire():
    session = Session.opened()
    options = SourceOptions(
        params=(ComponentParams(1, {"prompt": "cat"}),),
        roi=RoiRectangle(0, 0, 1, 1),
        fps="5/1",
        live=True,
    )

    run = session.run(Source(Asset("uuid-1"), options))

    assert session.sent() == [
        {
            "type": "setSource",
            "id": run,
            "assetUuid": "uuid-1",
            "params": [{"componentId": 1, "values": {"prompt": "cat"}}],
            "roi": {"type": "rectangle", "x": 0, "y": 0, "width": 1, "height": 1},
            "fps": "5/1",
            "live": True,
        }
    ]


def test_an_option_that_is_not_set_is_not_sent():
    session = Session.opened()

    run = session.run(url())

    assert session.sent() == [{"type": "setSource", "id": run, "url": "https://example.com/a.jpg"}]


@pytest.mark.parametrize(
    "build",
    [
        lambda: Url(" "),
        lambda: Asset(""),
        lambda: Upload("", STREAM),
        lambda: Group(()),
        lambda: StreamContent(bytes, length=-1),
    ],
    ids=["url", "asset", "upload", "group", "length"],
)
def test_a_source_that_can_never_run_is_refused_as_built(build: Callable[[], object]):
    with pytest.raises(EyePopError) as refused:
        build()

    assert refused.value.info.kind is ErrorKind.INVALID_CONFIG


def test_a_stream_failure_ends_the_run_with_the_very_exception_the_caller_raised():
    session, run = broken()

    session.hear(refusal("no_such_source", run))

    assert_stopped(session, run, outputs.StreamBroke(BROKEN))


def test_a_source_whose_stream_failed_ends_with_that_failure_after_a_reconnect():
    session, run = broken()
    session.fail(DROPPED)

    session.open()

    assert_stopped(session, run, outputs.StreamBroke(BROKEN))
    assert session.sent_types() == ["setPop"]


def test_a_close_ends_a_run_with_the_failure_its_stream_had():
    session, run = broken()

    session.feed(inputs.Quit())

    assert session.one(outputs.CloseRun) == outputs.CloseRun(run, outputs.StreamBroke(BROKEN))


def test_a_cancel_after_a_stream_failure_wins_over_a_terminal_failure_too():
    session, run = broken()
    session.feed(inputs.StopSource(run))

    session.fail(ExchangeFailed(401))

    assert_stopped(session, run, outputs.Finished())


def test_a_source_whose_stream_failed_meets_the_give_up_limit_with_that_failure():
    session, run = broken()
    session.run(url(live=True))
    session.fail(DROPPED)

    session.fail(UpgradeFailed(), after=15 * 60)

    assert_stopped(session, run, outputs.StreamBroke(BROKEN))


def test_a_stream_failure_is_never_the_last_error_even_when_it_is_an_sdk_error():
    session, run, read = reading()
    callers = EyePopError(ErrorInfo(ErrorKind.CONNECTION_FAILED, "the caller's own pipeline"))
    session.feed(read_failure(read, callers))

    session.hear(EndMessage(run, "stopped"))

    assert_stopped(session, run, outputs.StreamBroke(callers))
    assert session.state.diagnostics.last_error is None


def test_a_stream_failure_of_an_earlier_send_is_dropped():
    session, run, stale = reading()
    session.hear(refusal("overloaded", run))
    session.elapse(timers.Resend(run))
    session.hear(wire.Send(run, 100))
    fresh = session.one(outputs.ReadUpload)

    session.feed(read_failure(stale, BROKEN))
    assert session.out == ()

    session.feed(read_failure(fresh, BROKEN))
    assert session.sent_types() == ["stopSource"]


def test_a_whole_read_that_arrives_after_the_cancel_is_ignored():
    session = Session.opened()
    run = session.run(upload(StreamContent(bytes, length=10)))
    read = session.one(outputs.ReadUpload)
    session.feed(inputs.StopSource(run))

    session.feed(read_answer(read, bytes(10), last=True))

    assert (session.out, session.state.uploads.tasks) == ((), ())


def test_a_finite_source_kept_overloaded_ends_alone_after_the_give_up_window():
    session = Session.opened()
    run, live = session.run(url()), session.run(url(live=True))
    session.hear(refusal("overloaded", run), random=1.0)
    for _ in range(40):
        if session.of(outputs.CloseRun):
            break
        delay = session.one(outputs.StartTimer).delay
        session.elapse(timers.Resend(run), after=delay.total_seconds())
        session.hear(refusal("overloaded", run), after=1, random=1.0)

    assert session.run_error().error_code == "overloaded"
    assert [source.id for source in session.state.sources] == [live]
    assert session.elapsed >= timedelta(minutes=15)


def test_stopping_a_run_that_is_not_open_leaves_the_others_alone():
    session = Session.opened()
    session.run(url())
    before = session.state

    session.feed(inputs.StopSource("no-such-run"))

    assert (session.out, session.state) == ((), before)


def head_out_with_one_behind() -> tuple[Session, str, str]:
    session = Session.opened()
    head = session.run(url())
    session.hear(refusal("queue_full", head))
    behind = session.run(url())
    session.elapse(timers.Waiting(), after=10)
    assert session.state.waiting.probe == head
    return session, head, behind


def test_a_refusal_for_a_source_behind_the_head_that_is_out_changes_nothing():
    session, _, behind = head_out_with_one_behind()
    before = session.state

    session.hear(refusal("queue_full", behind))

    assert (session.out, session.state) == ((), before)


def test_a_preempting_source_ends_a_cancelled_waiting_source_stopped():
    session, head, behind = head_out_with_one_behind()
    session.feed(inputs.StopSource(head))

    session.feed(inputs.SetSource(url(mode=Mode.PREEMPT)))

    assert_stopped(session, head, outputs.Finished())
    assert outputs.Deliver(behind, EndMessage(behind, "preempted")) in session.out


def test_a_source_sent_again_that_is_cancelled_and_ends_unanswered_lets_the_head_go():
    session = Session.opened()
    resent, waiter = session.run(url()), session.run(url())
    session.hear(refusal("queue_full", waiter))
    session.fail(DROPPED)
    session.open()
    session.feed(inputs.StopSource(resent))

    session.hear(EndMessage(resent, "stopped"))

    assert [command["id"] for command in session.sent()] == [waiter]


@pytest.mark.parametrize("reason", ["eos", "error", "stopped"])
@pytest.mark.parametrize("live", [True, False], ids=["live", "finite"])
def test_an_end_for_a_source_the_waiting_list_holds_back_is_ignored(
    live: bool, reason: Literal["eos", "error", "stopped"]
):
    session = Session.opened()
    first, held = session.run(url()), session.run(url(live=live))
    session.hear(refusal("queue_full", first))
    session.hear(refusal("queue_full", held))
    before = session.state

    session.hear(EndMessage(held, reason))

    assert session.out == ()
    assert session.state == before


def test_an_end_for_the_live_head_that_is_out_schedules_its_resend():
    session = Session.opened()
    head = session.run(url(live=True))
    session.hear(refusal("queue_full", head))
    session.elapse(timers.Waiting())

    session.hear(EndMessage(head, "eos"))

    assert session.state.timers.is_armed(timers.Resend(head))


@pytest.mark.parametrize("first_is_cancelled", [True, False], ids=["at once", "later"])
def test_an_end_for_a_waiting_source_does_not_cost_a_finite_run_its_retry(first_is_cancelled: bool):
    session = Session.opened()
    first, live = session.run(url()), session.run(url(live=True))
    session.hear(refusal("queue_full", first))
    session.hear(refusal("queue_full", live))
    session.hear(EndMessage(live, "eos"))
    if first_is_cancelled:
        session.feed(inputs.StopSource(first))
        session.elapse(timers.Waiting())
    else:
        session.elapse(timers.Waiting())
        session.hear(wire.Result(first))
    assert [command["id"] for command in session.sent()] == [live]
    session.hear(wire.Result(live))
    finite = session.run(url())
    session.hear(wire.Result(finite))

    session.fail(DROPPED, after=20 * 60)

    assert session.of(outputs.CloseRun) == []
    assert session.state.source(finite) is not None


def test_the_wait_bound_does_not_end_the_head_that_is_out():
    session, head, behind = head_out_with_one_behind()

    session.feed(inputs.Ping(), after=16 * 60)

    assert session.one(outputs.CloseRun).run_id == behind
    assert [waiter.source_id for waiter in session.state.waiting.waiters] == [head]


def test_the_wait_bound_is_checked_in_every_step():
    session = Session.opened()
    session.hear(refusal("queue_full", session.run(url())))

    session.feed(inputs.Ping(), after=15 * 60)

    assert session.run_error().error_code == "queue_full"


def test_the_longest_wait_bound_does_not_overflow():
    session = Session.opened(Settings(wait_bound=timedelta.max))

    session.hear(refusal("queue_full", session.run(url())), after=1, random=1.0)

    assert session.one(outputs.StartTimer).delay == timedelta(seconds=1)


def test_a_source_that_came_back_on_an_earlier_socket_yields_to_one_that_comes_back_now():
    session = Session.opened()
    earlier, now = session.run(url()), session.run(url())
    for run in (earlier, now):
        session.hear(wire.Result(run))
    session.fail(DROPPED)
    session.open()
    session.hear(refusal("queue_full", earlier))
    session.hear(wire.Result(now))
    session.fail(DROPPED)
    session.open()

    session.hear(refusal("queue_full", now))

    assert [waiter.source_id for waiter in session.state.waiting.waiters] == [now, earlier]


def test_a_live_source_kept_overloaded_is_sent_again_past_the_give_up_window():
    session = Session.opened()
    live = session.run(url(live=True))
    session.hear(refusal("overloaded", live), random=1.0)

    while session.elapsed < timedelta(minutes=20):
        delay = session.one(outputs.StartTimer).delay
        session.elapse(timers.Resend(live), after=delay.total_seconds())
        assert session.sent_types() == ["setSource"]
        session.hear(refusal("overloaded", live), after=1, random=1.0)


def test_the_error_a_run_ends_with_is_the_last_error():
    session = Session.opened()

    session.hear(refusal("invalid_request", session.run(url())))

    assert session.state.diagnostics.last_error == session.run_error()
