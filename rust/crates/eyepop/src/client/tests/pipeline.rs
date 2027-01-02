use std::time::Duration;

use futures_util::StreamExt;
use serde_json::json;
use tokio::task::yield_now;
use tokio::time::timeout;

use super::streaming::{FakePipeline, ServerSocket, events_of};
use super::{FakeEyePop, exchanged, found_nothing, no_answer, with_key};
use crate::{ErrorCode, Photo, Run, RunEndReason, RunEvent};

const CAMERA: &str = "rtsp://front-door";

async fn read_one_result(pipeline: &mut FakePipeline, mut run: Run) -> (Run, ServerSocket) {
    let reading = tokio::spawn(async move {
        run.next().await;
        run
    });
    let mut server = pipeline.next_socket().await;
    server.start_source().await;
    let usage = json!({ "type": "usage", "milliComputeUnits": 500 });
    server.send_for_source(usage).await;
    server.send_prediction(1).await;
    let run = reading.await.unwrap();
    (run, server)
}

async fn assert_stopped_and_quit(server: &mut ServerSocket) {
    // Shorter than the wait for a heartbeat, which the server would go on answering.
    let stopping = async { [server.command().await, server.command().await] };
    let [stopped, quit] = timeout(Duration::from_secs(10), stopping).await.unwrap();
    assert_eq!(stopped, json!({ "type": "stopSource", "id": "source-1" }));
    assert_eq!(quit["type"], "quit");
}

#[tokio::test]
async fn every_run_of_a_pipeline_sends_its_pop_as_it_was_given() {
    let eyepop = FakeEyePop::answering([exchanged(), found_nothing(), found_nothing()]);
    let client = eyepop.client(with_key());
    let pop = json!({ "components": [], "newer": true });
    let pipeline = client.connect(pop);

    pipeline.run(Photo::bytes(b"cat".to_vec())).await.unwrap();
    pipeline.run(Photo::bytes(b"dog".to_vec())).await.unwrap();

    let sent_pop = r#"{"pop":{"components":[],"newer":true}}"#;
    for form in [eyepop.body_of(1), eyepop.body_of(2)] {
        assert!(form.contains(sent_pop), "{form}");
    }
}

#[tokio::test(start_paused = true)]
async fn dropping_a_pipeline_stops_every_source_even_of_a_run_nobody_reads() {
    let eyepop = FakeEyePop::answering([exchanged()]);
    let mut server_side = FakePipeline::new();
    let pipeline = server_side.client(&eyepop).connect("eyepop.person");
    let front = pipeline.run(CAMERA);
    let (_front, mut front_server) = read_one_result(&mut server_side, front).await;
    let back = pipeline.run("rtsp://back-door");
    let (_back, mut back_server) = read_one_result(&mut server_side, back).await;

    drop(pipeline);

    assert_stopped_and_quit(&mut front_server).await;
    assert_stopped_and_quit(&mut back_server).await;
}

#[tokio::test(start_paused = true)]
async fn a_run_in_progress_of_a_dropped_pipeline_ends_as_stopped_with_its_compute_units() {
    let eyepop = FakeEyePop::answering([exchanged()]);
    let mut server_side = FakePipeline::new();
    let pipeline = server_side.client(&eyepop).connect("eyepop.person");
    let run = pipeline.run(CAMERA);
    let (run, _server) = read_one_result(&mut server_side, run).await;
    let reading = tokio::spawn(events_of(run));
    yield_now().await;

    drop(pipeline);

    let events = timeout(Duration::from_secs(10), reading)
        .await
        .unwrap()
        .unwrap();
    let [Ok(RunEvent::End(end))] = events.as_slice() else {
        panic!("{events:?}");
    };
    assert_eq!(end.reason, RunEndReason::Stopped);
    assert_eq!(end.compute_units, 0.5);
}

#[tokio::test]
async fn a_run_not_yet_read_when_its_pipeline_is_dropped_fails_with_pipeline_closed() {
    let eyepop = FakeEyePop::default();
    let pipeline = eyepop.client(with_key()).connect("eyepop.person");
    let run: Run = pipeline.run(CAMERA);

    drop(pipeline);

    let events = events_of(run).await;
    let failures: Vec<Option<&ErrorCode>> =
        events.iter().map(|event| event.as_ref().err()).collect();
    assert_eq!(failures, [Some(&ErrorCode::PipelineClosed)]);
    assert_eq!(eyepop.sent_urls(), Vec::<String>::new());
}

#[tokio::test(start_paused = true)]
async fn an_awaited_photo_of_a_dropped_pipeline_fails_with_stopped() {
    let eyepop = FakeEyePop::answering([exchanged(), no_answer()]);
    let pipeline = eyepop.client(with_key()).connect("eyepop.person");
    let photo = Photo::bytes(b"cat".to_vec());
    let awaiting = tokio::spawn(IntoFuture::into_future(pipeline.run(photo)));
    while eyepop.sent_urls().len() < 2 {
        yield_now().await;
    }

    drop(pipeline);

    let answered = timeout(Duration::from_secs(10), awaiting).await.unwrap();
    let failure = answered.unwrap().unwrap_err();
    assert_eq!(failure.code, ErrorCode::Stopped);
}

#[tokio::test(start_paused = true)]
async fn a_run_that_finished_before_its_pipeline_was_dropped_still_ends_with_eos() {
    let eyepop = FakeEyePop::answering([exchanged()]);
    let mut server_side = FakePipeline::new();
    let pipeline = server_side.client(&eyepop).connect("eyepop.person");
    let run = pipeline.run(CAMERA);
    let (run, mut server) = read_one_result(&mut server_side, run).await;
    // The app reads nothing more, so this result is all the run has room for.
    server.send_prediction(2).await;
    server.end_source().await;
    assert_eq!(server.command().await["type"], "quit");

    drop(pipeline);

    let events = events_of(run).await;
    let ending = events.last();
    let ended = matches!(ending, Some(Ok(RunEvent::End(end))) if end.reason == RunEndReason::Eos);
    assert!(ended, "{events:?}");
}
