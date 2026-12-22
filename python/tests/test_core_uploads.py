import pytest
from session import (
    DROPPED,
    STREAM,
    Session,
    read_answer,
    refusal,
    upload,
    zeros,
)

from eyepop._core import inputs, outputs, timers, wire
from eyepop._core.frames import BinaryFrame, TextFrame
from eyepop._core.source import Group, Source, StreamContent, Upload, Url
from eyepop.protocol import EndMessage

EIGHT_MIB = 8 * 1024 * 1024
CHUNK = 64 * 1024


def frame_kinds(session: Session) -> list[str]:
    names = {1: "chunk", 2: "combined"}
    return [
        "text" if isinstance(send.frame, TextFrame) else names[send.frame.data[0]]
        for send in session.of(outputs.Send)
    ]


def chunked() -> tuple[Session, str]:
    session = Session.opened()
    return session, session.run(upload(STREAM))


def reading(credit: int) -> tuple[Session, str, outputs.ReadUpload]:
    session, run = chunked()
    session.hear(wire.Send(run, credit))
    return session, run, session.one(outputs.ReadUpload)


def group(*members: Url | Upload) -> tuple[Session, str]:
    session = Session.opened()
    return session, session.run(Source(Group(members)))


def test_bytes_of_8_mib_go_in_one_combined_frame():
    session = Session.opened()

    session.run(upload(zeros(EIGHT_MIB)))

    assert frame_kinds(session) == ["combined"]
    assert session.of(outputs.ReadUpload) == []


def test_bytes_over_8_mib_send_a_text_header_and_wait_for_credit():
    session = Session.opened()

    session.run(upload(zeros(EIGHT_MIB + 1)))

    assert session.sent()[0]["upload"] == {"contentType": "image/jpeg"}
    assert session.of(outputs.ReadUpload) == []


def test_a_short_stream_of_known_length_is_read_whole_then_sent_combined():
    session = Session.opened()
    session.run(upload(StreamContent(bytes, length=10)))
    read = session.one(outputs.ReadUpload)
    assert (read.count, read.extent) == (10, outputs.ReadExtent.WHOLE)
    assert session.of(outputs.Send) == []

    session.feed(read_answer(read, b"0123456789", last=True))

    frame = session.one(outputs.Send).frame
    assert isinstance(frame, BinaryFrame) and frame.data.endswith(b"0123456789")


def test_a_read_asks_for_at_most_64_kib_and_then_for_the_credit_left():
    session, _, read = reading(100_000)
    assert read.count == CHUNK

    session.feed(read_answer(read, bytes(CHUNK)))

    assert frame_kinds(session) == ["chunk"]
    assert session.one(outputs.ReadUpload).count == 100_000 - CHUNK


def test_the_last_read_sends_its_chunk_then_uploaded():
    session, run, read = reading(100)

    session.feed(read_answer(read, b"end", last=True))

    assert frame_kinds(session) == ["chunk", "text"]
    assert session.sent() == [{"type": "uploaded", "id": run}]


def test_an_empty_last_read_sends_no_empty_chunk():
    session, _, read = reading(100)

    session.feed(read_answer(read, last=True))

    assert session.sent_types() == ["uploaded"]
    assert frame_kinds(session) == ["text"]


def test_no_read_is_asked_for_without_credit_until_more_is_granted():
    session, run, read = reading(10)
    session.feed(read_answer(read, bytes(10)))
    assert session.of(outputs.ReadUpload) == []

    session.hear(wire.Credit(run, 20))

    assert session.one(outputs.ReadUpload).count == 20


def test_credit_during_a_read_asks_for_no_second_read():
    session, run, _ = reading(10)

    session.hear(wire.Credit(run, 20))

    assert session.out == ()


def test_a_known_length_ends_the_upload_even_when_the_credit_is_spent():
    session, run = group(Upload("image/png", zeros(10)))
    session.hear(wire.Send(run, 10, member=0))

    session.feed(read_answer(session.one(outputs.ReadUpload), bytes(10)))

    assert session.sent() == [{"type": "uploaded", "id": run, "member": 0}]


def test_a_read_never_asks_for_more_than_is_left_of_a_known_length():
    session, run = group(Upload("image/png", zeros(CHUNK + 7)))
    session.hear(wire.Send(run, EIGHT_MIB, member=0))

    session.feed(read_answer(session.one(outputs.ReadUpload), bytes(CHUNK)))

    assert session.one(outputs.ReadUpload).count == 7


def test_the_members_of_a_group_are_read_one_at_a_time_in_order():
    session, run = group(
        Upload("image/png", zeros(2048)), Url("https://example.com/a.jpg"), Upload("a/b", STREAM)
    )
    session.hear(wire.Send(run, 1000, member=2))
    assert session.of(outputs.ReadUpload) == []
    session.hear(wire.Send(run, 3000, member=0))
    first = session.one(outputs.ReadUpload)
    assert first.member == 0

    session.feed(read_answer(first, bytes(2048), last=True))

    second = session.one(outputs.ReadUpload)
    assert (second.member, second.count) == (2, 1000)


def test_a_grant_for_a_member_that_does_not_exist_reads_nothing():
    session, run = group(Upload("image/png", zeros(10)))

    session.hear(wire.Credit(run, 20, member=2**32))

    assert session.out == ()


def test_a_read_in_flight_when_its_source_ends_is_ignored():
    session, run, read = reading(100)
    session.hear(EndMessage(run, "error"))

    session.feed(read_answer(read, b"late"))

    assert session.out == ()


def test_after_a_reconnect_an_upload_starts_again_without_credit():
    session, _, stale = reading(100)
    session.fail(DROPPED)
    session.open()
    assert session.sent_types() == ["setPop", "setSource"]
    assert session.of(outputs.ReadUpload) == []

    session.feed(read_answer(stale, b"late"))

    assert session.out == ()


def test_a_read_of_an_earlier_send_is_not_credited_to_the_new_one():
    session, run, stale = reading(100)
    session.hear(refusal("overloaded", run))
    session.elapse(timers.Resend(run))
    session.hear(wire.Send(run, 100))
    fresh = session.one(outputs.ReadUpload)

    session.feed(read_answer(stale, b"late"))
    assert session.out == ()

    session.feed(read_answer(fresh, b"fresh"))
    assert frame_kinds(session) == ["chunk"]


@pytest.mark.parametrize("leaving", ["cancelled", "ended", "rejected", "overloaded", "uploaded"])
def test_when_the_current_upload_goes_away_the_next_one_with_credit_is_read(leaving: str):
    session = Session.opened()
    current = session.run(upload(STREAM))
    following = session.run(upload(STREAM))
    session.hear(wire.Send(following, 100))
    assert session.of(outputs.ReadUpload) == []

    match leaving:
        case "cancelled":
            session.feed(inputs.StopSource(current))
        case "ended":
            session.hear(EndMessage(current, "eos"))
        case "rejected":
            session.hear(refusal("invalid_request", current))
        case "overloaded":
            session.hear(refusal("overloaded", current))
        case _:
            session.hear(wire.Send(current, 100))
            session.feed(read_answer(session.one(outputs.ReadUpload), last=True))

    assert session.one(outputs.ReadUpload).source_id == following


def test_credit_after_a_reconnect_reads_for_the_new_send_not_the_one_in_flight():
    session, run, stale = reading(100)
    session.fail(DROPPED)
    session.open()

    session.hear(wire.Send(run, 100))

    assert session.one(outputs.ReadUpload).token != stale.token
