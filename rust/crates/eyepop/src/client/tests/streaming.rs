use std::sync::Arc;
use std::sync::atomic::{AtomicUsize, Ordering};
use std::time::Duration;

use futures_util::{FutureExt, SinkExt, StreamExt};
use serde_json::{Value, json};
use tokio::io::DuplexStream;
use tokio::sync::mpsc;
use tokio::task::JoinHandle;
use tokio::time::{Instant, sleep, timeout};
use tokio_tungstenite::WebSocketStream;
use tokio_tungstenite::tungstenite::protocol::frame::coding::CloseCode;
use tokio_tungstenite::tungstenite::protocol::{CloseFrame, Role};
use tokio_tungstenite::tungstenite::{Message, http as web_http};

use super::{FakeEyePop, exchanged, exchanged_for, found_nothing, with_key, with_key_and_timeout};
use crate::http::BoxFuture;
use crate::socket::WebSocket;
use crate::socket_opening::{OpenWebSocket, Opened};
use crate::{
    Client, ErrorCode, Media, Photo, Run, RunEndReason, RunEvent, SourceOptions, StatusState,
};

const VIDEO: &str = "https://example.com/clip.mp4";
const CAMERA: &str = "rtsp://front-door";

pub(super) struct ServerSocket {
    url: String,
    subprotocols: String,
    pub(super) web_socket: WebSocketStream<DuplexStream>,
}

/// Opens sockets to servers that the test plays. A refusal answers the opening instead, once.
pub(super) struct FakePipeline {
    pub(super) opened: mpsc::UnboundedReceiver<ServerSocket>,
    open_web_socket: OpenWebSocket,
}

impl FakePipeline {
    pub(super) fn new() -> Self {
        Self::built(1024, None)
    }

    /// Holds a whole burst of answers before the client reads any, so that they arrive together.
    pub(super) fn with_room_for_a_burst() -> Self {
        Self::built(1 << 20, None)
    }

    /// A refusal asks to be tried again after 5 seconds.
    fn refusing_first(refusal: Option<u16>) -> Self {
        Self::built(1024, refusal)
    }

    fn built(pipe: usize, refusal: Option<u16>) -> Self {
        let (opening, opened) = mpsc::unbounded_channel();
        let refusal = std::sync::Mutex::new(refusal);
        let open_web_socket: OpenWebSocket = Arc::new(move |_, request| {
            if let Some(status) = refusal.lock().unwrap().take() {
                let response = web_http::Response::builder()
                    .status(status)
                    .header("retry-after", 5);
                let response = response.body("").unwrap();
                let refused = Opened::Refused(response.into());
                let refusing: BoxFuture<_> = Box::pin(async move { Ok(refused) });
                return refusing;
            }
            let url = request.url().to_string();
            let offered = &request.headers()["sec-websocket-protocol"];
            let subprotocols = offered.to_str().unwrap().to_owned();
            let opening = opening.clone();
            Box::pin(async move {
                let (client_end, server_end) = tokio::io::duplex(pipe);
                let client = WebSocketStream::from_raw_socket(client_end, Role::Client, None).await;
                let web_socket =
                    WebSocketStream::from_raw_socket(server_end, Role::Server, None).await;
                let server = ServerSocket {
                    url,
                    subprotocols,
                    web_socket,
                };
                opening.send(server).ok().unwrap();
                let client: Box<dyn WebSocket> = Box::new(client);
                Ok(Opened::Socket(client))
            })
        });
        Self {
            opened,
            open_web_socket,
        }
    }

    /// Opens one socket. A later opening is refused after 100 ms, or never answered when there is
    /// no `refusal` of a status and a Retry-After. The count is of the later ones.
    pub(super) fn failing_all_but_the_first(
        refusal: Option<(u16, Option<u32>)>,
    ) -> (Self, Arc<AtomicUsize>) {
        let mut pipeline = Self::new();
        let open_first = pipeline.open_web_socket.clone();
        let openings = AtomicUsize::new(0);
        let later_openings = Arc::new(AtomicUsize::new(0));
        let counted = later_openings.clone();
        pipeline.open_web_socket = Arc::new(move |timeout, request| {
            if openings.fetch_add(1, Ordering::SeqCst) == 0 {
                return open_first(timeout, request);
            }
            counted.fetch_add(1, Ordering::SeqCst);
            let Some((status, retry_after)) = refusal else {
                return Box::pin(std::future::pending());
            };
            let mut response = web_http::Response::builder().status(status);
            if let Some(seconds) = retry_after {
                response = response.header("retry-after", seconds);
            }
            let refused = Opened::Refused(response.body("").unwrap().into());
            Box::pin(async move {
                sleep(Duration::from_millis(100)).await;
                Ok(refused)
            })
        });
        (pipeline, later_openings)
    }

    pub(super) fn run(&self, eyepop: &FakeEyePop, source: impl crate::IntoRun<Output = ()>) -> Run {
        let client = self.client(eyepop);
        client.run("eyepop.person", source)
    }

    pub(super) fn client(&self, eyepop: &FakeEyePop) -> Client {
        eyepop.client_with(with_key(), self.open_web_socket.clone())
    }

    pub(super) async fn next_socket(&mut self) -> ServerSocket {
        // Longer than any try or wait, so a socket that never opens fails the test.
        let opening = timeout(Duration::from_secs(600), self.opened.recv());
        opening.await.unwrap().unwrap()
    }
}

impl ServerSocket {
    /// The next command that is not a heartbeat. Each heartbeat on the way is answered.
    pub(super) async fn command(&mut self) -> Value {
        // Longer than any try or wait, so a command that never comes fails the test.
        let next_command = timeout(Duration::from_secs(600), self.next_command());
        next_command.await.unwrap()
    }

    async fn next_command(&mut self) -> Value {
        loop {
            let frame = self.web_socket.next().await.unwrap().unwrap();
            let command: Value = serde_json::from_str(frame.to_text().unwrap()).unwrap();
            if command["type"] != "ping" {
                return command;
            }
            self.send(json!({ "type": "pong", "id": "ping" })).await;
        }
    }

    /// As `send`, to a client that may have hung up already.
    pub(super) async fn offer(&mut self, message: Value) {
        let text = Message::text(message.to_string());
        let _ = self.web_socket.send(text).await;
    }

    pub(super) async fn send(&mut self, message: Value) {
        let frame = Message::text(message.to_string());
        self.web_socket.send(frame).await.unwrap();
    }

    pub(super) async fn send_for_source(&mut self, mut message: Value) {
        message["id"] = "source-1".into();
        self.send(message).await;
    }

    pub(super) async fn accept_source(&mut self) -> [Value; 2] {
        let set_pop = self.command().await;
        self.send(json!({ "type": "result", "id": "pop" })).await;
        let set_source = self.command().await;
        [set_pop, set_source]
    }

    pub(super) async fn start_source(&mut self) {
        self.accept_source().await;
        self.send_for_source(json!({ "type": "start" })).await;
    }

    pub(super) async fn send_prediction(&mut self, seconds: u32) {
        let prediction = json!({ "seconds": seconds });
        let message = json!({ "type": "prediction", "prediction": prediction });
        self.send_for_source(message).await;
    }

    pub(super) async fn end_source(&mut self) {
        let end = json!({ "type": "end", "reason": "eos" });
        self.send_for_source(end).await;
    }

    pub(super) async fn close(&mut self, reason: &'static str) {
        let close = CloseFrame {
            code: CloseCode::Policy,
            reason: reason.into(),
        };
        self.web_socket.close(Some(close)).await.unwrap();
    }
}

/// Plays the server beside the run, which the test reads.
fn serving<Served: Future<Output = ()> + Send + 'static>(
    mut pipeline: FakePipeline,
    serve: impl FnOnce(ServerSocket) -> Served + Send + 'static,
) -> JoinHandle<FakePipeline> {
    tokio::spawn(async move {
        let server = pipeline.next_socket().await;
        serve(server).await;
        pipeline
    })
}

pub(super) async fn events_of(mut run: Run) -> Vec<Result<RunEvent, ErrorCode>> {
    let mut events = Vec::new();
    while let Some(event) = run.next().await {
        events.push(event.map_err(|failure| failure.code));
    }
    events
}

fn seconds_of(event: &Result<RunEvent, ErrorCode>) -> Option<f64> {
    match event {
        Ok(RunEvent::Result(result)) => result.predictions[0].seconds,
        _ => None,
    }
}

pub(super) fn state_of(event: &Result<RunEvent, ErrorCode>) -> Option<StatusState> {
    match event {
        Ok(RunEvent::Status(status)) => Some(status.state.clone()),
        _ => None,
    }
}

pub(super) fn failure_of(event: &Result<RunEvent, ErrorCode>) -> Option<ErrorCode> {
    event.as_ref().err().cloned()
}

#[tokio::test]
async fn a_run_gives_results_and_statuses_in_order_and_then_its_end() {
    let eyepop = FakeEyePop::answering([exchanged()]);
    let pipeline = FakePipeline::new();
    let run = pipeline.run(&eyepop, VIDEO);
    serving(pipeline, |mut server| async move {
        server.accept_source().await;
        let warming = json!({ "type": "status", "state": "warming" });
        server.send_for_source(warming).await;
        server.send_for_source(json!({ "type": "start" })).await;
        server.send_prediction(1).await;
        server.send_for_source(json!({ "type": "newer" })).await;
        server.send_prediction(2).await;
        server.end_source().await;
    });

    let events = events_of(run).await;

    assert_eq!(events.len(), 4, "{events:?}");
    assert_eq!(state_of(&events[0]), Some(StatusState::Warming));
    assert_eq!(seconds_of(&events[1]), Some(1.0));
    assert_eq!(seconds_of(&events[2]), Some(2.0));
    let ended = matches!(&events[3], Ok(RunEvent::End(end)) if end.reason == RunEndReason::Eos);
    assert!(ended, "{events:?}");
}

#[tokio::test]
async fn the_socket_offers_the_token_and_sets_the_pop_before_the_source() {
    let eyepop = FakeEyePop::answering([exchanged()]);
    let mut pipeline = FakePipeline::new();
    let options = SourceOptions {
        fps: Some("1/2".to_owned()),
        ..SourceOptions::default()
    };
    let mut media = Media::url(VIDEO);
    media.options = options;
    let run = pipeline.run(&eyepop, media);
    tokio::spawn(events_of(run));

    let mut server = pipeline.next_socket().await;
    let commands = server.accept_source().await;

    assert_eq!(server.url, "https://pipeline.eyepop.ai/api/v1/pipeline");
    assert_eq!(server.subprotocols, "eyepop.v1, eyepop.bearer.token");
    let ability = json!({ "ability": "eyepop.person:latest", "type": "inference" });
    let pop = json!({ "components": [ability] });
    let set_pop = json!({ "type": "setPop", "id": "pop", "pop": pop });
    let set_source = json!({ "type": "setSource", "id": "source-1", "url": VIDEO, "fps": "1/2" });
    assert_eq!(commands, [set_pop, set_source]);
}

#[tokio::test]
async fn dropping_a_run_stops_the_source_and_quits() {
    let eyepop = FakeEyePop::answering([exchanged()]);
    let mut pipeline = FakePipeline::new();
    let mut run = pipeline.run(&eyepop, VIDEO);
    let playing = tokio::spawn(async move {
        run.next().await;
    });
    let mut server = pipeline.next_socket().await;
    server.start_source().await;
    server.send_prediction(1).await;

    playing.await.unwrap();

    let stopped = server.command().await;
    let quit = server.command().await;
    assert_eq!(stopped, json!({ "type": "stopSource", "id": "source-1" }));
    assert_eq!(quit["type"], "quit");
}

#[tokio::test]
async fn a_run_that_ends_quits_without_stopping_the_source() {
    let eyepop = FakeEyePop::answering([exchanged()]);
    let mut pipeline = FakePipeline::new();
    let run = pipeline.run(&eyepop, VIDEO);
    tokio::spawn(events_of(run));
    let mut server = pipeline.next_socket().await;
    server.start_source().await;

    server.end_source().await;

    let next_command = server.command().await;
    assert_eq!(next_command["type"], "quit");
}

#[tokio::test(start_paused = true)]
async fn a_silent_socket_is_closed_after_a_ping_goes_unanswered() {
    let eyepop = FakeEyePop::answering([exchanged()]);
    let pipeline = FakePipeline::new();
    let run = pipeline.run(&eyepop, VIDEO);
    let serving = serving(pipeline, |mut server| async move {
        server.start_source().await;
        sleep(Duration::from_secs(600)).await;
    });
    let started_at = Instant::now();

    let events = events_of(run).await;

    let failures: Vec<_> = events.iter().filter_map(failure_of).collect();
    assert_eq!(failures, [ErrorCode::ConnectionFailed]);
    assert_eq!(started_at.elapsed(), Duration::from_secs(40));
    serving.abort();
}

#[tokio::test(start_paused = true)]
async fn a_slow_reader_makes_the_socket_wait_and_loses_nothing() {
    let eyepop = FakeEyePop::answering([exchanged()]);
    let mut pipeline = FakePipeline::new();
    let mut run = pipeline.run(&eyepop, VIDEO);
    let reading = tokio::spawn(async move {
        let first = run.next().await;
        (first, run)
    });
    let mut server = pipeline.next_socket().await;
    server.start_source().await;
    let sending = tokio::spawn(async move {
        for seconds in 0..200 {
            server.send_prediction(seconds).await;
        }
        server.end_source().await;
        server
    });
    let (first, run) = reading.await.unwrap();

    sleep(Duration::from_secs(300)).await;
    let was_waiting = !sending.is_finished();
    let later = events_of(run).await;

    assert!(was_waiting);
    let first = first.unwrap().map_err(|failure| failure.code);
    let all = std::iter::once(&first).chain(&later);
    let received: Vec<_> = all.filter_map(seconds_of).collect();
    let sent: Vec<_> = (0..200).map(f64::from).collect();
    assert_eq!(received, sent);
}

#[tokio::test]
async fn a_source_that_ends_with_an_error_fails_the_run() {
    let eyepop = FakeEyePop::answering([exchanged()]);
    let pipeline = FakePipeline::new();
    let run = pipeline.run(&eyepop, VIDEO);
    serving(pipeline, |mut server| async move {
        server.start_source().await;
        let end = json!({ "type": "end", "reason": "error", "message": "no such file" });
        server.send_for_source(end).await;
    });

    let events = events_of(run).await;

    let failures: Vec<_> = events.iter().filter_map(failure_of).collect();
    assert_eq!(failures, [ErrorCode::SourceFailed]);
}

#[tokio::test]
async fn a_refused_pop_fails_the_run_with_its_code() {
    let eyepop = FakeEyePop::answering([exchanged()]);
    let pipeline = FakePipeline::new();
    let run = pipeline.run(&eyepop, VIDEO);
    serving(pipeline, |mut server| async move {
        server.command().await;
        let refusal = json!({ "type": "error", "id": "pop", "error": "invalid_pop" });
        server.send(refusal).await;
    });

    let events = events_of(run).await;

    let failures: Vec<_> = events.iter().filter_map(failure_of).collect();
    assert_eq!(failures, [ErrorCode::InvalidPop]);
}

#[tokio::test(start_paused = true)]
async fn a_video_dropped_before_it_starts_is_tried_again() {
    let eyepop = FakeEyePop::answering([exchanged()]);
    let pipeline = FakePipeline::new();
    let run = pipeline.run(&eyepop, VIDEO);
    tokio::spawn(async move {
        let mut pipeline = pipeline;
        let mut first_server = pipeline.next_socket().await;
        first_server.accept_source().await;
        first_server.close("pipeline_stopped").await;
        let mut second_server = pipeline.next_socket().await;
        second_server.start_source().await;
        second_server.end_source().await;
        sleep(Duration::from_secs(600)).await;
    });

    let events = events_of(run).await;

    assert_eq!(state_of(&events[0]), Some(StatusState::Retrying));
    let ended = matches!(events.last(), Some(Ok(RunEvent::End(_))));
    assert!(ended, "{events:?}");
}

#[tokio::test(start_paused = true)]
async fn a_started_video_fails_when_its_connection_drops() {
    let eyepop = FakeEyePop::answering([exchanged()]);
    let pipeline = FakePipeline::new();
    let run = pipeline.run(&eyepop, VIDEO);
    let serving = serving(pipeline, |mut server| async move {
        server.start_source().await;
        server.close("pipeline_stopped").await;
    });

    let events = events_of(run).await;

    let failures: Vec<_> = events.iter().filter_map(failure_of).collect();
    assert_eq!(failures, [ErrorCode::ConnectionFailed]);
    let mut pipeline = serving.await.unwrap();
    assert!(pipeline.opened.try_recv().is_err());
}

#[tokio::test(start_paused = true)]
async fn a_dropped_livestream_connects_again_and_keeps_counting_compute_units() {
    let eyepop = FakeEyePop::answering([exchanged()]);
    let mut pipeline = FakePipeline::new();
    let run = pipeline.run(&eyepop, CAMERA);
    tokio::spawn(async move {
        let mut first_server = pipeline.next_socket().await;
        first_server.start_source().await;
        let usage = json!({ "type": "usage", "milliComputeUnits": 500 });
        first_server.send_for_source(usage).await;
        first_server.close("pipeline_stopped").await;
        let mut second_server = pipeline.next_socket().await;
        second_server.start_source().await;
        let usage = json!({ "type": "usage", "milliComputeUnits": 250 });
        second_server.send_for_source(usage).await;
        second_server.end_source().await;
        sleep(Duration::from_secs(600)).await;
    });

    let events = events_of(run).await;

    assert_eq!(state_of(&events[0]), Some(StatusState::Retrying));
    let compute_units = match events.last() {
        Some(Ok(RunEvent::End(end))) => Some(end.compute_units),
        _ => None,
    };
    assert_eq!(compute_units, Some(0.75), "{events:?}");
}

#[tokio::test(start_paused = true)]
async fn a_livestream_keeps_trying_past_the_timeout() {
    let eyepop = FakeEyePop::answering([exchanged()]);
    let mut pipeline = FakePipeline::new();
    let config = with_key_and_timeout(5);
    let client = eyepop.client_with(config, pipeline.open_web_socket.clone());
    let run = client.run("eyepop.person", CAMERA);
    tokio::spawn(events_of(run));
    let started_at = Instant::now();

    while started_at.elapsed() < Duration::from_secs(20) {
        let mut server = pipeline.next_socket().await;
        server.accept_source().await;
    }
}

#[tokio::test]
async fn a_camera_failure_fails_even_a_livestream() {
    let eyepop = FakeEyePop::answering([exchanged()]);
    let pipeline = FakePipeline::new();
    let run = pipeline.run(&eyepop, CAMERA);
    serving(pipeline, |mut server| async move {
        server.start_source().await;
        let end = json!({ "type": "end", "reason": "error", "message": "no signal" });
        server.send_for_source(end).await;
    });

    let events = events_of(run).await;

    let failures: Vec<_> = events.iter().filter_map(failure_of).collect();
    assert_eq!(failures, [ErrorCode::SourceFailed]);
}

#[tokio::test(start_paused = true)]
async fn a_try_that_does_not_start_is_stopped_and_tried_again() {
    let eyepop = FakeEyePop::answering([exchanged()]);
    let mut pipeline = FakePipeline::new();
    let run = pipeline.run(&eyepop, VIDEO);
    tokio::spawn(events_of(run));
    let mut server = pipeline.next_socket().await;
    server.accept_source().await;

    let stopped = server.command().await;
    let next_try = timeout(Duration::from_secs(5), pipeline.next_socket()).await;

    assert_eq!(stopped["type"], "stopSource");
    assert!(next_try.is_ok());
}

async fn send_statuses(server: &mut ServerSocket, states: &[&str]) {
    for state in states {
        let status = json!({ "type": "status", "state": state });
        server.send_for_source(status).await;
    }
}

/// Reads the first event, leaves the run unread for ten minutes, then reads the rest.
async fn read_with_a_long_break(mut run: Run) -> Vec<Result<RunEvent, ErrorCode>> {
    let first = run.next().await.unwrap();
    sleep(Duration::from_secs(600)).await;
    let mut events = vec![first.map_err(|failure| failure.code)];
    events.extend(events_of(run).await);
    events
}

#[tokio::test(start_paused = true)]
async fn a_video_that_started_while_the_app_was_not_reading_is_not_tried_again() {
    let eyepop = FakeEyePop::answering([exchanged()]);
    let pipeline = FakePipeline::new();
    let run = pipeline.run(&eyepop, VIDEO);
    serving(pipeline, |mut server| async move {
        server.accept_source().await;
        send_statuses(&mut server, &["queued"]).await;
        // The app has read `queued` and is away.
        let pause = timeout(Duration::from_secs(1), server.command()).await;
        assert!(pause.is_err());
        // More than the socket holds for a run, so the rest waits behind them for the app.
        send_statuses(&mut server, &["warming"; 25]).await;
        // EyePop starts just after the app is back, long after a try's time has passed.
        let until_started = timeout(Duration::from_secs(600), server.next_command()).await;
        assert!(until_started.is_err());
        server.send_for_source(json!({ "type": "start" })).await;
        server.end_source().await;
        server.command().await;
    });

    let events = read_with_a_long_break(run).await;

    let ended = matches!(events.last(), Some(Ok(RunEvent::End(_))));
    assert!(ended, "{events:?}");
    let retried = events.iter().filter_map(state_of);
    let retried = retried.filter(|state| *state == StatusState::Retrying);
    assert_eq!(retried.count(), 0, "{events:?}");
}

#[tokio::test(start_paused = true)]
async fn a_token_eyepop_says_has_expired_is_not_used_again() {
    let answers = [exchanged_for("first"), exchanged_for("second")];
    let eyepop = FakeEyePop::answering(answers);
    let mut pipeline = FakePipeline::new();
    let run = pipeline.run(&eyepop, VIDEO);
    tokio::spawn(events_of(run));
    let mut server = pipeline.next_socket().await;
    server.accept_source().await;

    server.close("credential_expired").await;
    let next_server = pipeline.next_socket().await;

    let offered = next_server.subprotocols;
    assert_eq!(offered, "eyepop.v1, eyepop.bearer.second");
}

#[tokio::test]
async fn a_refused_upgrade_renews_the_token_once() {
    let answers = [exchanged_for("first"), exchanged_for("second")];
    let eyepop = FakeEyePop::answering(answers);
    let mut pipeline = FakePipeline::refusing_first(Some(401));
    let run = pipeline.run(&eyepop, VIDEO);
    tokio::spawn(events_of(run));

    let server = pipeline.next_socket().await;

    assert_eq!(server.subprotocols, "eyepop.v1, eyepop.bearer.second");
}

#[tokio::test(start_paused = true)]
async fn a_busy_upgrade_is_tried_again_after_as_long_as_it_asks() {
    let eyepop = FakeEyePop::answering([exchanged()]);
    let pipeline = FakePipeline::refusing_first(Some(503));
    let mut run = pipeline.run(&eyepop, VIDEO);

    let first = run.next().await;

    let retry_in = match first {
        Some(Ok(RunEvent::Status(status))) => status.retry_in,
        _ => None,
    };
    assert_eq!(retry_in, Some(Duration::from_secs(5)));
}

#[tokio::test]
async fn a_photos_run_streams_its_result_and_its_end() {
    let eyepop = FakeEyePop::answering([exchanged(), found_nothing()]);
    let client = eyepop.client(with_key_and_timeout(60));
    let photo = Photo::bytes(b"cat".to_vec());
    let mut run = client.run("eyepop.person", photo);

    let first = run.next().await;
    let second = run.next().await;
    let third = run.next().await;

    assert!(matches!(first, Some(Ok(RunEvent::Result(_)))), "{first:?}");
    assert!(matches!(second, Some(Ok(RunEvent::End(_)))), "{second:?}");
    assert!(third.is_none(), "{third:?}");
}

#[tokio::test]
async fn a_run_that_is_never_read_opens_no_socket() {
    let eyepop = FakeEyePop::answering([exchanged()]);
    let mut pipeline = FakePipeline::new();

    let _run = pipeline.run(&eyepop, VIDEO);
    for _ in 0..100 {
        tokio::task::yield_now().await;
    }

    assert!(pipeline.opened.try_recv().is_err());
}

#[tokio::test(start_paused = true)]
async fn a_run_goes_on_while_the_app_is_not_reading_it() {
    let eyepop = FakeEyePop::answering([exchanged()]);
    let mut pipeline = FakePipeline::new();
    let mut run = pipeline.run(&eyepop, VIDEO);

    let first = run.next().now_or_never();
    let mut server = pipeline.next_socket().await;
    let [_, set_source] = server.accept_source().await;

    assert!(first.is_none());
    assert_eq!(set_source["type"], "setSource");
}

#[tokio::test(start_paused = true)]
async fn a_run_that_ends_quits_before_the_app_reads_its_end() {
    let eyepop = FakeEyePop::answering([exchanged()]);
    let mut pipeline = FakePipeline::new();
    let mut run = pipeline.run(&eyepop, VIDEO);

    let first = run.next().now_or_never();
    let mut server = pipeline.next_socket().await;
    server.start_source().await;
    // The app reads nothing, so this result is all the run has room for.
    server.send_prediction(1).await;
    server.end_source().await;
    let next_command = server.command().await;

    assert!(first.is_none());
    assert_eq!(next_command["type"], "quit");
}
