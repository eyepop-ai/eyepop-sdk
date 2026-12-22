use super::session::{
    Session, bytes, dropped, live, of, only, read_answer, stream, upload, upload_source,
};
use crate::engine::io::{ReadExtent, ReadUpload, StreamPosition};
use crate::engine::source::{Media, Member};
use crate::engine::timers::TimerKind;
use serde_json::json;
use std::ops::ControlFlow;

const EIGHT_MIB: usize = 8 * 1024 * 1024;

impl Session {
    fn grant(&mut self, id: &str, credit: u64) {
        self.hear(json!({"type": "send", "id": id, "credit": credit}));
    }

    fn grant_member(&mut self, id: &str, member: u64, credit: u64) {
        self.hear(json!({"type": "send", "id": id, "credit": credit, "member": member}));
    }

    fn answer(&mut self, read: &ReadUpload, length: usize, stream: StreamPosition) {
        self.feed(read_answer(read, vec![0; length], stream));
    }
}

fn chunked() -> (Session, String) {
    let mut session = Session::opened();
    let id = session.set_source(upload_source(stream(None)));
    (session, id)
}

fn mixed_group() -> (Session, String) {
    let mut session = Session::opened();
    let id = session.set_source(of(Media::Group(vec![
        Member::Upload(upload(bytes(2048))),
        Member::Url("https://example.com/a.jpg".to_string()),
        Member::Upload(upload(stream(None))),
    ])));
    (session, id)
}

#[test]
fn bytes_of_8_mib_go_as_one_combined_frame_and_nothing_is_read() {
    let mut session = Session::opened();

    session.set_source(upload_source(bytes(EIGHT_MIB)));

    assert_eq!(only(session.sent_binary())[0], 0x02);
    assert_eq!(session.reads(), []);
}

#[test]
fn bytes_over_8_mib_are_chunked_and_nothing_is_read_before_credit() {
    let mut session = Session::opened();

    let id = session.set_source(upload_source(bytes(EIGHT_MIB + 1)));

    assert_eq!(
        session.sent(),
        [json!({"type": "setSource", "id": id, "upload": {"contentType": "image/jpeg"}})]
    );
    assert_eq!(session.reads(), []);
}

#[test]
fn a_stream_of_a_small_known_length_is_sent_combined_once_it_is_read() {
    let mut session = Session::opened();
    session.set_source(upload_source(stream(Some(10))));
    let read = only(session.reads());
    assert_eq!(read.extent, ReadExtent::Whole(10));
    assert_eq!(session.sent().len() + session.sent_binary().len(), 0);

    session.answer(&read, 10, StreamPosition::AtEnd);

    assert_eq!(only(session.sent_binary())[0], 0x02);
}

#[test]
fn credit_is_spent_in_chunks_of_at_most_64_kib() {
    let (mut session, id) = chunked();
    session.grant(&id, 100_000);
    let first = only(session.reads());
    assert_eq!(first.extent, ReadExtent::UpTo(65_536));

    session.answer(&first, 65_536, StreamPosition::MoreToRead);

    assert_eq!(only(session.sent_binary()).len(), 1 + 65_536);
    assert_eq!(only(session.reads()).extent, ReadExtent::UpTo(34_464));
}

#[test]
fn the_end_of_the_stream_sends_the_last_chunk_then_uploaded() {
    let (mut session, id) = chunked();
    session.grant(&id, 100);
    let read = only(session.reads());

    session.answer(&read, 5, StreamPosition::AtEnd);

    assert_eq!(only(session.sent_binary()), [0x01, 0, 0, 0, 0, 0]);
    assert_eq!(session.sent(), [json!({"type": "uploaded", "id": id})]);
}

#[test]
fn an_empty_last_read_sends_no_empty_chunk() {
    let (mut session, id) = chunked();
    session.grant(&id, 100);
    let read = only(session.reads());

    session.answer(&read, 0, StreamPosition::AtEnd);

    assert_eq!(session.sent_binary(), Vec::<Vec<u8>>::new());
    assert_eq!(only(session.sent())["type"], "uploaded");
}

#[test]
fn reading_stops_when_the_credit_is_spent_and_goes_on_with_more_credit() {
    let (mut session, id) = chunked();
    session.grant(&id, 10);
    let read = only(session.reads());
    session.answer(&read, 10, StreamPosition::MoreToRead);
    assert_eq!(session.reads(), []);

    session.hear(json!({"type": "credit", "id": id, "bytes": 20}));

    assert_eq!(only(session.reads()).extent, ReadExtent::UpTo(20));
}

#[test]
fn credit_that_arrives_during_a_read_asks_for_no_second_read() {
    let (mut session, id) = chunked();
    session.grant(&id, 10);

    session.grant(&id, 10);

    assert_eq!(session.reads(), []);
}

#[test]
fn a_credit_for_a_member_that_is_no_upload_wakes_nothing() {
    let (mut session, id) = mixed_group();

    for member in [1, 3, 1 << 32] {
        session.grant_member(&id, member, 20);
        assert_eq!(session.reads(), []);
    }
}

#[test]
fn one_upload_reads_at_a_time_and_the_next_starts_when_it_is_uploaded() {
    let (mut session, first) = chunked();
    let second = session.set_source(upload_source(stream(None)));
    session.grant(&second, 100);
    assert_eq!(session.reads(), []);
    session.grant(&first, 100);
    let read = only(session.reads());
    assert_eq!(read.run_id, first);

    session.answer(&read, 5, StreamPosition::AtEnd);

    assert_eq!(only(session.reads()).run_id, second);
}

#[test]
fn a_group_uploads_its_members_in_member_order() {
    let (mut session, id) = mixed_group();
    session.grant_member(&id, 2, 1000);
    assert_eq!(session.reads(), []);
    session.grant_member(&id, 0, 3000);
    let read = only(session.reads());
    assert_eq!(
        (read.member, read.extent),
        (Some(0), ReadExtent::UpTo(2048))
    );

    session.answer(&read, 2048, StreamPosition::AtEnd);

    assert_eq!(
        session.sent(),
        [json!({"type": "uploaded", "id": id, "member": 0})]
    );
    let next = only(session.reads());
    assert_eq!(
        (next.member, next.extent),
        (Some(2), ReadExtent::UpTo(1000))
    );
}

#[test]
fn an_upload_of_known_length_is_uploaded_when_its_bytes_are_sent_though_the_credit_is_spent() {
    let (mut session, id) = mixed_group();
    session.grant_member(&id, 0, 2048);
    let read = only(session.reads());

    session.answer(&read, 2048, StreamPosition::MoreToRead);

    assert_eq!(only(session.sent())["type"], "uploaded");
    assert_eq!(session.reads(), []);
}

#[test]
fn an_upload_of_known_length_never_asks_for_more_than_is_left() {
    let mut session = Session::opened();
    let length = EIGHT_MIB as u64 + 100;
    let id = session.set_source(upload_source(stream(Some(length))));
    session.grant(&id, length + 5000);

    let asked = (0..).try_fold(0, |asked, _| {
        let read = only(session.reads());
        let ReadExtent::UpTo(count) = read.extent else {
            panic!("a chunk is read whole");
        };
        session.answer(
            &read,
            usize::try_from(count).unwrap(),
            StreamPosition::MoreToRead,
        );
        if session.reads().is_empty() {
            ControlFlow::Break(asked + count)
        } else {
            ControlFlow::Continue(asked + count)
        }
    });

    assert_eq!(asked, ControlFlow::Break(length));
}

#[test]
fn an_answer_to_a_read_of_an_upload_that_ended_is_ignored() {
    let (mut session, id) = chunked();
    session.grant(&id, 100);
    let read = only(session.reads());
    session.hear(json!({"type": "end", "id": id, "reason": "error"}));

    session.answer(&read, 5, StreamPosition::MoreToRead);

    assert_eq!(session.out, []);
}

#[test]
fn an_upload_starts_again_from_its_header_with_no_credit_after_a_reconnect() {
    let (mut session, id) = chunked();
    session.grant(&id, 100);
    let stale = only(session.reads());
    session.fail(dropped());

    session.open();

    assert_eq!(
        session.sent()[1]["upload"],
        json!({"contentType": "image/jpeg"})
    );
    assert_eq!(session.reads(), []);
    session.answer(&stale, 5, StreamPosition::MoreToRead);
    assert_eq!(session.out, []);
}

#[test]
fn an_answer_to_a_read_of_an_earlier_send_is_not_credited_to_the_new_send() {
    let (mut session, id) = chunked();
    session.grant(&id, 100);
    let stale = only(session.reads());
    session.refuse(&id, "overloaded");
    session.elapse(&TimerKind::Resend(id.clone()));
    session.grant(&id, 100);
    let fresh = only(session.reads());
    assert_eq!(stale.epoch, fresh.epoch);

    session.answer(&stale, 5, StreamPosition::MoreToRead);
    assert_eq!(session.out, []);

    session.answer(&fresh, 5, StreamPosition::MoreToRead);
    assert_eq!(session.sent_binary().len(), 1);
}

#[test]
fn the_next_upload_starts_to_read_when_the_current_one_goes_away() {
    type GoAway = fn(&mut Session, &str);
    let ways: [(&str, GoAway); 4] = [
        ("cancelled", |session, id| session.cancel(id)),
        ("ended", |session, id| {
            session.hear(json!({"type": "end", "id": id, "reason": "stopped"}))
        }),
        ("rejected", |session, id| {
            session.refuse(id, "invalid_request")
        }),
        ("overloaded", |session, id| session.refuse(id, "overloaded")),
    ];
    for (way, go_away) in ways {
        let mut session = Session::opened();
        let current = session.set_source(live(upload_source(stream(None))));
        let next = session.set_source(upload_source(stream(None)));
        session.grant(&next, 100);

        go_away(&mut session, &current);

        assert_eq!(only(session.reads()).run_id, next, "{way}");
    }
}

#[test]
fn credit_of_an_earlier_socket_does_not_count_after_a_reconnect() {
    let (mut session, first) = chunked();
    let second = session.set_source(upload_source(stream(None)));
    session.grant(&second, 100);
    session.fail(dropped());
    session.open();

    session.hear(json!({"type": "end", "id": first, "reason": "stopped"}));

    assert_eq!(session.reads(), []);
}
