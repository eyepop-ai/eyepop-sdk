from dataclasses import asdict
from datetime import timedelta

import pytest
from session import ANOTHER_POP, DROPPED, Session, refusal, url

from eyepop._core import inputs, outputs, timers, wire
from eyepop._core.errors import ErrorKind
from eyepop._core.settings import Settings
from eyepop._core.state import Phase
from eyepop._core.supervision import ExchangeFailed, SocketClosed, UpgradeFailed
from eyepop.protocol import DroppedMessage, EndMessage

UNREACHABLE = UpgradeFailed()
EXPIRED = SocketClosed(1008, "credential_expired")


def seconds(count: float) -> timedelta:
    return timedelta(seconds=count)


def backing_off() -> Session:
    session = Session.opened()
    session.run(url(live=True))
    session.fail(DROPPED, random=1.0)
    return session


def dropped_with_token_left(left: float, settings: Settings | None = None) -> Session:
    session = Session(settings)
    session.feed(inputs.SetSource(url(live=True)))
    session.exchanged(seconds(left))
    session.open()
    session.fail(DROPPED, random=0.0)
    return session


def test_a_close_by_the_caller_goes_idle_for_that_reason():
    session = Session.opened()

    session.feed(inputs.Quit())

    idle = outputs.GoIdle(outputs.SocketHealth.USABLE, outputs.ClosedByCaller())
    assert session.one(outputs.GoIdle) == idle


def test_an_idle_socket_the_server_closed_goes_idle_for_that_reason():
    session = Session.opened()

    session.fail(SocketClosed(1000, "idle"))

    idle = outputs.GoIdle(outputs.SocketHealth.FAILED, outputs.ClosedAsIdle())
    assert session.one(outputs.GoIdle) == idle


def gave_up(session: Session) -> tuple[outputs.SocketHealth, ErrorKind]:
    idle = session.one(outputs.GoIdle)
    assert isinstance(idle.reason, outputs.GaveUp)
    assert idle.reason.cause == session.state.diagnostics.last_error
    return idle.socket, idle.reason.cause.kind


def test_a_terminal_failure_goes_idle_with_its_cause():
    session = Session.opened()

    session.fail(SocketClosed(1009, "message_too_big"))

    assert gave_up(session) == (outputs.SocketHealth.FAILED, ErrorKind.CLOSED)


def test_the_give_up_limit_goes_idle_with_the_cause_of_the_last_attempt():
    session = Session.opened()
    session.fail(DROPPED)

    session.fail(UNREACHABLE, after=15 * 60)

    assert gave_up(session) == (outputs.SocketHealth.FAILED, ErrorKind.CONNECTION_FAILED)


def test_a_refused_set_pop_of_a_reconnect_goes_idle_with_the_refusal():
    session = Session.opened()
    session.fail(DROPPED)
    session.open()

    session.hear(refusal("pop_invalid", session.sent()[0]["id"]))

    assert gave_up(session) == (outputs.SocketHealth.USABLE, ErrorKind.COMMAND_REJECTED)


@pytest.mark.parametrize(("left", "margin"), [(61, 60), (60, 60), (11, 10)])
def test_a_token_that_outlasts_the_margin_is_used_again(left: float, margin: float):
    session = dropped_with_token_left(left, Settings(token_margin=seconds(margin)))

    assert session.one(outputs.Connect).token is outputs.TokenUse.HELD


@pytest.mark.parametrize(("left", "margin"), [(59, 60), (1, 60), (-5, 60), (9, 10)])
def test_a_token_within_the_margin_is_exchanged_again(left: float, margin: float):
    session = dropped_with_token_left(left, Settings(token_margin=seconds(margin)))

    assert session.one(outputs.Connect).token is outputs.TokenUse.EXCHANGE


def test_the_token_is_judged_when_the_backoff_ends_not_when_it_began():
    session = dropped_with_token_left(100)
    session.open()
    session.fail(DROPPED, random=1.0)

    session.elapse(timers.Backoff(), after=41)

    assert session.one(outputs.Connect).token is outputs.TokenUse.EXCHANGE


def test_a_forced_exchange_stays_owed_through_a_backoff_and_a_failed_exchange():
    session = Session.opened()
    session.run(url(live=True))
    session.fail(EXPIRED)
    assert session.one(outputs.Connect).token is outputs.TokenUse.EXCHANGE

    session.fail(ExchangeFailed(503), random=1.0)
    session.elapse(timers.Backoff())

    assert session.one(outputs.Connect).token is outputs.TokenUse.EXCHANGE


def test_a_forced_exchange_is_paid_once_a_token_arrives():
    session = Session.opened()
    session.run(url(live=True))
    session.fail(EXPIRED)
    session.exchanged(timedelta(hours=1))
    session.open()

    session.fail(DROPPED, random=0.0)

    assert session.one(outputs.Connect).token is outputs.TokenUse.HELD


def test_a_token_that_arrives_after_the_close_is_ignored():
    session = Session()
    session.feed(inputs.Ping())
    session.feed(inputs.Quit())
    before = session.state

    session.exchanged(timedelta(minutes=5))

    assert session.state == before


def test_the_backoff_doubles_with_each_failure_of_a_series():
    session = Session.opened()
    delays: list[timedelta | None] = []

    for failure in (DROPPED, UNREACHABLE, UNREACHABLE):
        session.fail(failure, random=1.0)
        delays.append(session.connect_delay())

    assert delays == [seconds(1), seconds(2), seconds(4)]


@pytest.mark.parametrize(("healthy_for", "delay"), [(29, 4), (30, 1)])
def test_only_a_healthy_period_starts_the_backoff_again(healthy_for: float, delay: float):
    session = Session.opened()
    session.fail(DROPPED)
    session.fail(UNREACHABLE)
    session.open()

    session.fail(DROPPED, after=healthy_for, random=1.0)

    assert session.connect_delay() == seconds(delay)


@pytest.mark.parametrize(("healthy_for", "delay"), [(2, 2), (31, 0)])
def test_only_the_first_expired_credential_of_a_series_reconnects_at_once(
    healthy_for: float, delay: float
):
    session = Session.opened()
    session.fail(EXPIRED)
    session.open()

    session.fail(EXPIRED, after=healthy_for, random=1.0)

    assert session.connect_delay() == seconds(delay)


def test_a_retry_after_of_hours_waits_no_longer_than_the_cap():
    session = Session.opened()

    session.fail(DROPPED)
    session.fail(UpgradeFailed(503, timedelta(hours=6)), random=0.0)

    assert session.connect_delay() == seconds(60)


def test_an_upgrade_refusal_later_in_a_series_exchanges_again_after_a_backoff():
    session = Session.opened()
    session.fail(DROPPED)

    session.fail(UpgradeFailed(401), random=1.0)

    assert session.connect_delay() == seconds(2)
    assert session.state.credential.exchange_owed


def test_a_second_upgrade_refusal_is_terminal():
    session = Session.opened()
    session.fail(DROPPED)
    session.fail(UpgradeFailed(401))

    session.fail(UpgradeFailed(403))

    assert session.state.phase is Phase.IDLE


def test_a_socket_that_opens_gives_an_upgrade_refusal_its_retry_back():
    session = Session.opened()
    session.fail(DROPPED)
    session.fail(UpgradeFailed(401))
    session.open()
    session.fail(DROPPED)

    session.fail(UpgradeFailed(401))

    assert session.connect_delay() is not None


def test_a_connect_from_idle_gives_an_upgrade_refusal_its_retry_back():
    session = Session()
    session.feed(inputs.Ping())
    session.fail(UpgradeFailed(401))
    session.fail(UpgradeFailed(401))
    assert session.state.phase is Phase.IDLE
    session.feed(inputs.Ping())

    session.fail(UpgradeFailed(401))

    assert session.connect_delay() == seconds(0)


def test_sockets_that_open_and_fail_again_still_reach_the_give_up_limit():
    session = Session.opened()
    run = session.run(url())

    for _ in range(15):
        session.fail(DROPPED, after=5)
        assert session.of(outputs.CloseRun) == []
        session.open(after=55)
    session.fail(DROPPED, after=5)

    assert session.one(outputs.CloseRun).run_id == run


def test_a_healthy_period_starts_the_give_up_clock_again():
    session = Session.opened()
    session.run(url())
    session.fail(DROPPED)
    session.open()

    session.fail(DROPPED, after=16 * 60)

    assert session.of(outputs.CloseRun) == []


def test_a_resend_that_went_out_starts_the_healthy_time():
    session = Session.opened()
    run = session.run(url())
    session.hear(refusal("overloaded", run), after=1)
    session.elapse(timers.Resend(run), after=1)

    session.fail(DROPPED, after=31, random=1.0)

    assert session.connect_delay() == seconds(1)


def test_the_wait_for_a_resend_is_not_healthy_time():
    session = Session.opened()
    first, second = session.run(url()), session.run(url())
    session.hear(refusal("overloaded", first), after=40, random=1.0)
    assert session.one(outputs.StartTimer).delay == seconds(1)

    session.hear(refusal("overloaded", second), after=31, random=1.0)

    assert session.one(outputs.StartTimer).delay == seconds(2)


def test_cancelling_a_source_that_waits_for_its_resend_starts_the_healthy_clock():
    session = Session.opened()
    cancelled = session.run(url())
    session.run(url())
    session.hear(refusal("overloaded", cancelled), after=1)
    session.feed(inputs.StopSource(cancelled))

    session.fail(DROPPED, after=16 * 60, random=1.0)

    assert session.of(outputs.CloseRun) == []
    assert session.connect_delay() == seconds(1)


def test_cancelling_any_other_source_leaves_the_healthy_clock_alone():
    session = backing_off()
    before = session.state.series

    session.feed(inputs.StopSource("2"), after=5)

    assert session.state.series == before


def test_a_command_while_backing_off_asks_for_no_second_connect():
    session = backing_off()

    session.feed(inputs.Ping())

    assert session.out == (outputs.Issued("3"),)
    assert session.state.phase is Phase.BACKING_OFF


def test_what_a_socket_reports_while_backing_off_changes_nothing():
    session = backing_off()
    before = session.state

    for incoming in (
        inputs.Failed(before.epoch, UNREACHABLE),
        inputs.Opened(before.epoch),
        inputs.Received(before.epoch, DroppedMessage("2", 1)),
        inputs.Reading(before.epoch),
        inputs.Malformed(before.epoch, "late"),
    ):
        session.feed(incoming)
        assert (session.out, session.state) == ((), before)


def test_a_socket_that_opens_twice_is_accepted_once():
    session = Session.opened()

    session.open()

    assert session.out == ()


def test_an_open_socket_drops_what_another_epoch_reports_of_an_upload():
    session = Session.opened()
    before = session.state

    for epoch in (before.epoch - 1, before.epoch + 1):
        for incoming in (
            inputs.UploadRead(epoch, "2", 1, b"x", False),
            inputs.UploadFailed(epoch, "2", 1, OSError()),
            inputs.Malformed(epoch, "not JSON"),
        ):
            session.feed(incoming)
            assert (session.out, session.state) == ((), before)


def test_malformed_frames_are_counted_and_the_last_one_kept():
    session = Session.opened()

    session.feed(inputs.Malformed(session.state.epoch, "not JSON"))
    session.feed(inputs.Malformed(session.state.epoch, "missing id"))

    diagnostics = session.state.diagnostics
    assert session.out == ()
    assert (diagnostics.malformed, diagnostics.last_malformed) == (2, "missing id")


def test_a_run_that_ends_normally_keeps_the_last_error():
    session = Session.opened()
    refused, finished = session.run(url()), session.run(url())
    session.hear(refusal("invalid_request", refused))
    before = session.state.diagnostics

    session.hear(EndMessage(finished, "eos"))

    assert session.state.diagnostics == before


def test_a_command_after_the_close_makes_closed_the_last_error():
    session = Session.opened()
    session.feed(inputs.Quit())

    session.feed(inputs.SetPop(ANOTHER_POP))

    last = session.state.diagnostics.last_error
    assert last is not None and last.kind is ErrorKind.CLOSED


def test_reading_again_before_a_frame_counts_one_wait():
    session = Session.opened()
    session.read()
    before = session.state

    session.read(after=5)

    assert (session.out, session.state) == ((), before)


def test_a_liveness_timer_that_finds_nobody_waiting_arms_nothing_more():
    session = Session.opened()
    session.read()
    session.hear(wire.Pong("x"), after=5)

    session.elapse(timers.Liveness(), after=25)

    assert (session.out, session.state.timers.armed) == ((), ())


def test_the_liveness_window_is_a_setting():
    session = Session.opened(Settings(liveness=seconds(10)))

    session.read()

    assert session.one(outputs.StartTimer).delay == seconds(5)


def test_a_new_socket_starts_with_a_clean_liveness_clock():
    session = Session.opened()
    session.read()
    session.elapse(timers.Liveness(), after=30)
    session.fail(DROPPED)

    session.open()

    assert (session.state.listening.since, session.state.listening.pinged) == (None, False)
    assert session.state.timers.armed == ()


def test_a_timer_armed_again_gets_an_id_of_its_own():
    session = Session.opened()
    run = session.run(url())
    session.hear(refusal("overloaded", run))
    first = session.timer(timers.Resend(run))
    session.elapse(timers.Resend(run))

    session.hear(refusal("overloaded", run))

    assert session.timer(timers.Resend(run)) != first


def test_the_default_settings():
    assert asdict(Settings()) == {
        "initial_delay": seconds(1),
        "cap_delay": seconds(60),
        "healthy_duration": seconds(30),
        "give_up_duration": timedelta(minutes=15),
        "token_margin": seconds(60),
        "liveness": seconds(60),
        "waiting_limit": 256,
        "wait_bound": timedelta(minutes=15),
    }
