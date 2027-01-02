use std::io;
use std::path::PathBuf;
use std::pin::Pin;
use std::task::{Context, Poll};
use std::time::Duration;

use futures_util::{FutureExt, StreamExt};
use serde_json::{Value, json};
use tokio::io::{AsyncRead, AsyncWriteExt, ReadBuf, duplex};
use tokio::time::{Instant, sleep, timeout};
use tokio_tungstenite::tungstenite::Message;

use super::streaming::{FakePipeline, ServerSocket, events_of, failure_of, state_of};
use super::{FakeEyePop, exchanged};
use crate::{ErrorCode, Media, RunEvent, SourceOptions, StatusState};

const CHUNK_OF_UPLOAD: u8 = 1;

impl ServerSocket {
    /// The bytes of the next chunk. Heartbeats on the way go unanswered.
    async fn chunk(&mut self) -> String {
        loop {
            let frame = self.web_socket.next().await.unwrap().unwrap();
            if let Message::Binary(bytes) = frame {
                assert_eq!(bytes[0], CHUNK_OF_UPLOAD);
                return String::from_utf8(bytes[1..].to_vec()).unwrap();
            }
        }
    }

    async fn give_send(&mut self, credit: usize) {
        let send = json!({ "type": "send", "credit": credit });
        self.send_for_source(send).await;
    }

    async fn give_credit(&mut self, bytes: usize) {
        let credit = json!({ "type": "credit", "bytes": bytes });
        self.send_for_source(credit).await;
    }

    async fn start_and_end_source(&mut self) {
        self.send_for_source(json!({ "type": "start" })).await;
        self.end_source().await;
    }
}

struct BrokenReader;

impl AsyncRead for BrokenReader {
    fn poll_read(self: Pin<&mut Self>, _: &mut Context, _: &mut ReadBuf) -> Poll<io::Result<()>> {
        let broken = io::Error::from(io::ErrorKind::BrokenPipe);
        Poll::Ready(Err(broken))
    }
}

fn uploaded() -> Value {
    json!({ "type": "uploaded", "id": "source-1" })
}

fn ended(events: &[Result<RunEvent, ErrorCode>]) -> bool {
    matches!(events.last(), Some(Ok(RunEvent::End(_))))
}

#[tokio::test]
async fn a_file_is_uploaded_in_slices_within_its_credit_and_then_played() {
    let eyepop = FakeEyePop::answering([exchanged()]);
    let mut pipeline = FakePipeline::new();
    let run = pipeline.run(&eyepop, "file:///videos/clip.mov");
    let playing = tokio::spawn(events_of(run));
    let mut server = pipeline.next_socket().await;
    let [_, set_source] = server.accept_source().await;

    server.give_send(4).await;
    let first_slice = server.chunk().await;
    server.give_credit(100).await;
    let second_slice = server.chunk().await;
    let after_the_last_slice = server.command().await;
    server.start_and_end_source().await;

    let upload = json!({ "contentType": "video/quicktime" });
    let expected = json!({ "type": "setSource", "id": "source-1", "upload": upload });
    assert_eq!(set_source, expected);
    assert_eq!([first_slice, second_slice], ["0123", "456789"]);
    assert_eq!(after_the_last_slice, uploaded());
    let events = playing.await.unwrap();
    assert!(ended(&events), "{events:?}");
}

#[tokio::test]
async fn a_reader_is_uploaded_as_untyped_video() {
    let eyepop = FakeEyePop::answering([exchanged()]);
    let mut pipeline = FakePipeline::new();
    let media = Media::reader(b"frames".as_slice());
    let run = pipeline.run(&eyepop, media);
    tokio::spawn(events_of(run));
    let mut server = pipeline.next_socket().await;
    let [_, set_source] = server.accept_source().await;

    server.give_send(100).await;
    let slice = server.chunk().await;

    assert_eq!(set_source["upload"], json!({ "contentType": "video/*" }));
    assert_eq!(slice, "frames");
    assert_eq!(server.command().await, uploaded());
}

#[tokio::test]
async fn a_file_that_cannot_be_read_fails_the_run_before_eyepop_is_contacted() {
    let eyepop = FakeEyePop::default();
    let pipeline = FakePipeline::new();
    let run = pipeline.run(&eyepop, PathBuf::from("missing.mp4"));

    let events = events_of(run).await;

    let failures: Vec<_> = events.iter().filter_map(failure_of).collect();
    assert_eq!(failures, [ErrorCode::FileUnreadable]);
    assert_eq!(eyepop.sent_urls(), Vec::<String>::new());
}

#[tokio::test(start_paused = true)]
async fn a_try_does_not_time_the_upload_but_does_time_the_start_after_it() {
    let eyepop = FakeEyePop::answering([exchanged()]);
    let mut pipeline = FakePipeline::new();
    let run = pipeline.run(&eyepop, "clip.mp4");
    let playing = tokio::spawn(events_of(run));
    let mut server = pipeline.next_socket().await;
    server.accept_source().await;
    server.give_send(4).await;
    server.chunk().await;

    for _ in 0..30 {
        sleep(Duration::from_secs(10)).await;
        server.send(json!({ "type": "pong", "id": "ping" })).await;
    }
    server.give_credit(100).await;
    server.chunk().await;
    assert_eq!(server.command().await, uploaded());
    let uploaded_at = Instant::now();
    let stopped = server.command().await;

    assert_eq!(stopped["type"], "stopSource");
    assert_eq!(uploaded_at.elapsed(), Duration::from_secs(180));
    playing.abort();
}

#[tokio::test(start_paused = true)]
async fn an_upload_goes_on_while_the_app_is_busy() {
    let eyepop = FakeEyePop::answering([exchanged()]);
    let mut pipeline = FakePipeline::new();
    let mut run = pipeline.run(&eyepop, "clip.mp4");
    let first = run.next().now_or_never();
    let mut server = pipeline.next_socket().await;
    server.accept_source().await;
    server.give_send(4).await;
    server.chunk().await;
    // The app reads nothing, so the second status finds no room and holds up the events.
    for _ in 0..2 {
        let warming = json!({ "type": "status", "state": "warming" });
        server.send_for_source(warming).await;
    }

    sleep(Duration::from_secs(35)).await;
    server.give_credit(100).await;
    let next_slice = timeout(Duration::from_secs(5), server.chunk()).await;

    assert!(first.is_none());
    assert_eq!(next_slice.as_deref(), Ok("456789"));
}

#[tokio::test(start_paused = true)]
async fn credit_reaches_an_upload_however_many_came_while_the_app_was_busy() {
    let eyepop = FakeEyePop::answering([exchanged()]);
    let mut pipeline = FakePipeline::new();
    let media = Media::reader([b'x'; 100].as_slice());
    let mut run = pipeline.run(&eyepop, media);
    let first = run.next().now_or_never();
    let mut server = pipeline.next_socket().await;
    server.accept_source().await;
    server.give_send(1).await;
    server.chunk().await;
    for _ in 0..2 {
        let warming = json!({ "type": "status", "state": "warming" });
        server.send_for_source(warming).await;
    }

    let all_sent = async {
        for _ in 0..40 {
            server.give_credit(1).await;
            server.chunk().await;
        }
    };
    let sent = timeout(Duration::from_secs(5), all_sent).await;

    assert!(first.is_none());
    assert!(sent.is_ok());
}

#[tokio::test]
async fn a_reader_that_fails_during_its_upload_fails_the_run() {
    let eyepop = FakeEyePop::answering([exchanged()]);
    let mut pipeline = FakePipeline::new();
    let run = pipeline.run(&eyepop, Media::reader(BrokenReader));
    let playing = tokio::spawn(events_of(run));
    let mut server = pipeline.next_socket().await;
    server.accept_source().await;

    server.give_send(4).await;
    let events = playing.await.unwrap();

    let failures: Vec<_> = events.iter().filter_map(failure_of).collect();
    assert_eq!(failures, [ErrorCode::FileUnreadable]);
}

#[tokio::test(start_paused = true)]
async fn a_long_upload_is_not_taken_for_a_silent_socket() {
    let eyepop = FakeEyePop::answering([exchanged()]);
    let mut pipeline = FakePipeline::new();
    let (mut camera, reader) = duplex(64);
    let run = pipeline.run(&eyepop, Media::reader(reader));
    let playing = tokio::spawn(events_of(run));
    let mut server = pipeline.next_socket().await;
    server.accept_source().await;
    server.give_send(100).await;

    for _ in 0..8 {
        sleep(Duration::from_secs(15)).await;
        camera.write_all(b"frame").await.unwrap();
        assert_eq!(server.chunk().await, "frame");
    }
    drop(camera);
    server.start_and_end_source().await;

    let events = playing.await.unwrap();
    assert!(ended(&events), "{events:?}");
}

#[tokio::test(start_paused = true)]
async fn a_chunk_sent_earlier_does_not_keep_a_silent_socket_open() {
    let eyepop = FakeEyePop::answering([exchanged()]);
    let mut pipeline = FakePipeline::new();
    let (mut camera, reader) = duplex(64);
    let run = pipeline.run(&eyepop, Media::reader(reader));
    let playing = tokio::spawn(events_of(run));
    let mut server = pipeline.next_socket().await;
    server.accept_source().await;
    server.give_send(100).await;
    camera.write_all(b"frame").await.unwrap();
    server.chunk().await;
    let last_chunk_at = Instant::now();

    let events = playing.await.unwrap();

    let failures: Vec<_> = events.iter().filter_map(failure_of).collect();
    assert_eq!(failures, [ErrorCode::ConnectionFailed]);
    assert!(last_chunk_at.elapsed() <= Duration::from_secs(60));
}

#[tokio::test(start_paused = true)]
async fn a_file_is_sent_again_from_its_start_when_a_try_fails_before_the_video_starts() {
    let eyepop = FakeEyePop::answering([exchanged()]);
    let mut pipeline = FakePipeline::new();
    let run = pipeline.run(&eyepop, "clip.mp4");
    tokio::spawn(events_of(run));
    let mut first_server = pipeline.next_socket().await;
    first_server.accept_source().await;
    first_server.give_send(4).await;
    first_server.chunk().await;

    first_server.close("pipeline_stopped").await;
    let mut second_server = pipeline.next_socket().await;
    second_server.accept_source().await;
    second_server.give_send(4).await;

    assert_eq!(second_server.chunk().await, "0123");
}

#[tokio::test(start_paused = true)]
async fn a_reader_that_was_read_is_not_tried_again() {
    let eyepop = FakeEyePop::answering([exchanged()]);
    let mut pipeline = FakePipeline::new();
    let media = Media::reader(b"frames".as_slice());
    let run = pipeline.run(&eyepop, media);
    let playing = tokio::spawn(events_of(run));
    let mut server = pipeline.next_socket().await;
    server.accept_source().await;
    server.give_send(3).await;
    server.chunk().await;

    server.close("pipeline_stopped").await;
    let events = playing.await.unwrap();

    let failures: Vec<_> = events.iter().filter_map(failure_of).collect();
    assert_eq!(failures, [ErrorCode::ConnectionFailed]);
    assert!(
        events
            .iter()
            .all(|event| state_of(event) != Some(StatusState::Retrying))
    );
}

#[tokio::test(start_paused = true)]
async fn a_reader_that_was_not_read_is_tried_again() {
    let eyepop = FakeEyePop::answering([exchanged()]);
    let mut pipeline = FakePipeline::new();
    let mut media = Media::reader(b"frames".as_slice());
    media.options = SourceOptions {
        live: Some(true),
        ..SourceOptions::default()
    };
    let run = pipeline.run(&eyepop, media);
    tokio::spawn(events_of(run));
    let mut first_server = pipeline.next_socket().await;
    first_server.accept_source().await;

    first_server.close("pipeline_stopped").await;
    let mut second_server = pipeline.next_socket().await;
    second_server.accept_source().await;
    second_server.give_send(100).await;

    assert_eq!(second_server.chunk().await, "frames");
}

#[tokio::test(start_paused = true)]
async fn a_reader_that_has_given_nothing_yet_is_tried_again() {
    let eyepop = FakeEyePop::answering([exchanged()]);
    let mut pipeline = FakePipeline::new();
    let (mut camera, reader) = duplex(64);
    let run = pipeline.run(&eyepop, Media::reader(reader));
    tokio::spawn(events_of(run));
    let mut first_server = pipeline.next_socket().await;
    first_server.accept_source().await;
    first_server.give_send(100).await;
    // Time for the upload to be waiting on the reader.
    sleep(Duration::from_secs(1)).await;

    first_server.close("pipeline_stopped").await;
    let mut second_server = pipeline.next_socket().await;
    second_server.accept_source().await;
    camera.write_all(b"frame").await.unwrap();
    second_server.give_send(100).await;

    assert_eq!(second_server.chunk().await, "frame");
}

#[tokio::test]
async fn a_reader_that_was_run_cannot_be_run_again() {
    let eyepop = FakeEyePop::answering([exchanged()]);
    let mut pipeline = FakePipeline::new();
    let media = Media::reader(b"frames".as_slice());
    let mut first_run = pipeline.run(&eyepop, media.clone());
    let playing = tokio::spawn(async move {
        first_run.next().await;
    });
    pipeline.next_socket().await;

    let events = events_of(pipeline.run(&eyepop, media)).await;

    let failures: Vec<_> = events.iter().filter_map(failure_of).collect();
    assert_eq!(failures, [ErrorCode::FileUnreadable]);
    playing.abort();
}

#[tokio::test]
async fn dropping_a_run_during_an_upload_stops_the_source_and_quits() {
    let eyepop = FakeEyePop::answering([exchanged()]);
    let mut pipeline = FakePipeline::new();
    let mut run = pipeline.run(&eyepop, "clip.mp4");
    let playing = tokio::spawn(async move {
        run.next().await;
    });
    let mut server = pipeline.next_socket().await;
    server.accept_source().await;
    server.give_send(4).await;
    server.chunk().await;

    playing.abort();

    let stopped = server.command().await;
    let quit = server.command().await;
    assert_eq!(stopped, json!({ "type": "stopSource", "id": "source-1" }));
    assert_eq!(quit["type"], "quit");
}
