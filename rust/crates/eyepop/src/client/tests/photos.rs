use std::time::Duration;

use std::sync::Arc;
use std::sync::atomic::{AtomicUsize, Ordering};

use futures_util::{FutureExt, StreamExt};
use serde_json::{Value, json};
use tokio::task::JoinHandle;
use tokio::time::{Instant, sleep, timeout};
use tokio_tungstenite::tungstenite::Message;

use super::streaming::{FakePipeline, ServerSocket};
use super::{FakeEyePop, exchanged, found_nothing, with_key};
use crate::{Error, ErrorCode, Photo, RunEndReason, RunEvent, Source, SourceOptions, StatusState};

const DOG: &str = "https://example.com/dog.jpg";
const CAT: &str = "https://example.com/cat.jpg";

/// A `setSource` and the bytes that came with it, if any.
pub(super) async fn set_source(server: &mut ServerSocket) -> (Value, Vec<u8>) {
    let next_frame = async {
        loop {
            match server.web_socket.next().await.unwrap().unwrap() {
                Message::Binary(combined) => {
                    assert_eq!(combined[0], 2);
                    let length = u32::from_be_bytes(combined[1..5].try_into().unwrap());
                    let header_ends_at = 5 + length as usize;
                    let command = serde_json::from_slice(&combined[5..header_ends_at]).unwrap();
                    return (command, combined[header_ends_at..].to_vec());
                }
                frame => {
                    let command: Value = serde_json::from_str(frame.to_text().unwrap()).unwrap();
                    if command["type"] != "ping" {
                        return (command, Vec::new());
                    }
                    server.send(json!({ "type": "pong", "id": "ping" })).await;
                }
            }
        }
    };
    let frame = timeout(Duration::from_secs(600), next_frame);
    frame.await.unwrap()
}

pub(super) async fn socket_with_pop(pipeline: &mut FakePipeline) -> ServerSocket {
    let mut server = pipeline.next_socket().await;
    let set_pop = server.command().await;
    assert_eq!(set_pop["type"], "setPop");
    server.send(json!({ "type": "result", "id": "pop" })).await;
    server
}

pub(super) async fn send_for(server: &mut ServerSocket, id: &str, mut message: Value) {
    message["id"] = id.into();
    server.send(message).await;
}

pub(super) async fn answer(server: &mut ServerSocket, id: &str, seconds: u32) {
    let prediction = json!({ "seconds": seconds });
    let messages = [
        json!({ "type": "result" }),
        json!({ "type": "start" }),
        json!({ "type": "prediction", "prediction": prediction }),
        json!({ "type": "end", "reason": "eos", "milliComputeUnits": 1000 }),
    ];
    for message in messages {
        send_for(server, id, message).await;
    }
}

fn running(
    pipeline: &FakePipeline,
    eyepop: &FakeEyePop,
    photo: Photo,
) -> JoinHandle<Result<crate::Result, Error>> {
    let client = pipeline.client(eyepop);
    let run = client.run("eyepop.person", photo);
    tokio::spawn(async move { run.await })
}

fn with_options(photo: Photo, options: SourceOptions) -> Photo {
    Photo { options, ..photo }
}

#[tokio::test]
async fn an_asset_goes_by_its_id_over_its_own_socket() {
    let eyepop = FakeEyePop::answering([exchanged()]);
    let mut pipeline = FakePipeline::new();
    let run = running(&pipeline, &eyepop, Photo::asset("asset-1"));
    let mut server = socket_with_pop(&mut pipeline).await;

    let (command, _) = set_source(&mut server).await;
    answer(&mut server, "photo-1", 1).await;
    let result = run.await.unwrap().unwrap();

    assert_eq!(command["assetUuid"], "asset-1");
    assert_eq!(result.compute_units, 1.0);
    assert_eq!(server.command().await["type"], "quit");
    assert!(matches!(result.source, Source::Photo(photo) if photo.asset_uuid() == Some("asset-1")));
}

#[tokio::test]
async fn a_photo_at_an_address_goes_by_it_and_can_be_awaited() {
    let eyepop = FakeEyePop::answering([exchanged()]);
    let mut pipeline = FakePipeline::new();
    let run = running(&pipeline, &eyepop, Photo::url(DOG));
    let mut server = socket_with_pop(&mut pipeline).await;

    let (command, _) = set_source(&mut server).await;
    answer(&mut server, "photo-1", 1).await;
    let result = run.await.unwrap().unwrap();

    assert_eq!(command["url"], DOG);
    assert_eq!(result.predictions[0].seconds, Some(1.0));
    assert!(matches!(result.source, Source::Photo(photo) if photo.address() == Some(DOG)));
}

#[tokio::test]
async fn a_group_goes_as_one_source_with_its_uploaded_members_back_to_back() {
    let eyepop = FakeEyePop::answering([exchanged()]);
    let mut pipeline = FakePipeline::new();
    let members = [
        Photo::bytes("abc"),
        Photo::url(CAT),
        Photo::url("file://photos/dog.jpg"),
    ];
    let options = SourceOptions {
        fps: Some("1/2".to_owned()),
        ..SourceOptions::default()
    };
    let group = with_options(Photo::group(members), options);
    let run = running(&pipeline, &eyepop, group);
    let mut server = socket_with_pop(&mut pipeline).await;

    let (command, media) = set_source(&mut server).await;
    answer(&mut server, "photo-1", 1).await;
    run.await.unwrap().unwrap();

    let expected = json!([
        { "upload": { "contentType": "image/*", "bytes": 3 } },
        { "url": CAT },
        { "upload": { "contentType": "image/jpeg", "bytes": 3 } },
    ]);
    assert_eq!(command["group"], expected);
    assert_eq!(command["fps"], "1/2");
    assert_eq!(media, b"abcdog");
}

#[tokio::test]
async fn a_group_of_a_group_is_an_invalid_request() {
    let eyepop = FakeEyePop::answering([exchanged()]);
    let mut pipeline = FakePipeline::new();
    let inner = Photo::group([Photo::url(DOG)]);
    let run = running(&pipeline, &eyepop, Photo::group([inner]));
    let _server = socket_with_pop(&mut pipeline).await;

    let failure = run.await.unwrap().unwrap_err();

    assert_eq!(failure.code, ErrorCode::InvalidRequest);
}

#[tokio::test]
async fn a_photo_that_records_has_its_media_id_on_its_result() {
    let eyepop = FakeEyePop::answering([exchanged()]);
    let mut pipeline = FakePipeline::new();
    let options = SourceOptions {
        media_cache_seconds: Some(60),
        ..SourceOptions::default()
    };
    let recorded = with_options(Photo::bytes("cat"), options);
    let run = running(&pipeline, &eyepop, recorded);
    let mut server = socket_with_pop(&mut pipeline).await;

    let (command, media) = set_source(&mut server).await;
    let start = json!({ "type": "start", "mediaId": "recorded" });
    send_for(&mut server, "photo-1", start).await;
    let end = json!({ "type": "end", "reason": "eos" });
    send_for(&mut server, "photo-1", end).await;
    let result = run.await.unwrap().unwrap();

    assert_eq!(command["mediaCacheSeconds"], 60);
    assert_eq!(command["upload"]["contentType"], "image/*");
    assert_eq!(media, b"cat");
    assert_eq!(result.media_id.as_deref(), Some("recorded"));
}

#[tokio::test]
async fn the_options_of_a_plain_photo_go_beside_the_pop() {
    let eyepop = FakeEyePop::answering([exchanged(), found_nothing()]);
    let client = eyepop.client(with_key());
    let options = SourceOptions {
        fps: Some("1/2".to_owned()),
        ..SourceOptions::default()
    };
    let photo = with_options(Photo::bytes("cat"), options);

    client.run("eyepop.person", photo).await.unwrap();

    let form = eyepop.body_of(1);
    assert!(form.contains(r#"{"fps":"1/2","pop":{"#), "{form}");
}

#[tokio::test]
async fn dropping_the_run_of_a_photo_stops_its_source() {
    let eyepop = FakeEyePop::answering([exchanged()]);
    let mut pipeline = FakePipeline::new();
    let run = running(&pipeline, &eyepop, Photo::url(DOG));
    let mut server = socket_with_pop(&mut pipeline).await;
    set_source(&mut server).await;
    send_for(&mut server, "photo-1", json!({ "type": "start" })).await;

    run.abort();

    let stopped = server.command().await;
    assert_eq!(stopped, json!({ "type": "stopSource", "id": "photo-1" }));
    assert_eq!(server.command().await["type"], "quit");
}

#[tokio::test(start_paused = true)]
async fn a_photo_waiting_in_line_is_not_tried_again() {
    let eyepop = FakeEyePop::answering([exchanged()]);
    let mut pipeline = FakePipeline::new();
    let run = running(&pipeline, &eyepop, Photo::url(DOG));
    let mut server = socket_with_pop(&mut pipeline).await;
    set_source(&mut server).await;
    send_for(&mut server, "photo-1", json!({ "type": "result" })).await;

    // Longer than a try.
    let waiting = timeout(Duration::from_secs(500), server.command()).await;
    answer(&mut server, "photo-1", 1).await;

    assert!(waiting.is_err(), "{waiting:?}");
    run.await.unwrap().unwrap();
}

#[tokio::test(start_paused = true)]
async fn a_photo_that_gets_no_answer_is_stopped_and_sent_again_as_another() {
    let eyepop = FakeEyePop::answering([exchanged()]);
    let mut pipeline = FakePipeline::new();
    let run = running(&pipeline, &eyepop, Photo::url(DOG));
    let mut server = socket_with_pop(&mut pipeline).await;
    set_source(&mut server).await;

    let stopped = server.command().await;
    let (again, _) = set_source(&mut server).await;
    answer(&mut server, "photo-2", 1).await;

    assert_eq!(stopped, json!({ "type": "stopSource", "id": "photo-1" }));
    assert_eq!(again["id"], "photo-2");
    run.await.unwrap().unwrap();
}

#[tokio::test]
async fn a_preempted_photo_throws_stopped() {
    let eyepop = FakeEyePop::answering([exchanged()]);
    let mut pipeline = FakePipeline::new();
    let run = running(&pipeline, &eyepop, Photo::url(DOG));
    let mut server = socket_with_pop(&mut pipeline).await;
    set_source(&mut server).await;

    let end = json!({ "type": "end", "reason": "preempted" });
    send_for(&mut server, "photo-1", end).await;

    let failure = run.await.unwrap().unwrap_err();
    assert_eq!(failure.code, ErrorCode::Stopped);
}

#[test]
fn a_printed_photo_never_shows_the_user_info_or_query_of_its_address() {
    let address = "https://admin:hunter2@example.com/dog.jpg?token=swordfish";
    let group = Photo::group([Photo::url(address)]);

    let printed = format!("{group:?}");

    assert!(!printed.contains("hunter2"), "{printed}");
    assert!(!printed.contains("swordfish"), "{printed}");
    assert!(printed.contains("example.com/dog.jpg"), "{printed}");
}

async fn photo_id(server: &mut ServerSocket, address: &str) -> String {
    let (command, _) = set_source(server).await;
    assert_eq!(command["url"], address);
    command["id"].as_str().unwrap().to_owned()
}

fn running_list(
    pipeline: &FakePipeline,
    eyepop: &FakeEyePop,
    photos: Vec<Photo>,
) -> JoinHandle<Result<Vec<crate::Result>, Error>> {
    let client = pipeline.client(eyepop);
    let run = client.run("eyepop.person", photos);
    tokio::spawn(async move { run.await })
}

fn dog_and_cat() -> Vec<Photo> {
    vec![Photo::url(DOG), Photo::url(CAT)]
}

fn address_of(result: &crate::Result) -> Option<&str> {
    match &result.source {
        Source::Photo(photo) => photo.address(),
        Source::Media(_) => None,
    }
}

fn seconds_of(results: &[crate::Result]) -> Vec<Option<f64>> {
    let first_seconds = |result: &crate::Result| result.predictions.first()?.seconds;
    results.iter().map(first_seconds).collect()
}

#[tokio::test]
async fn results_come_in_the_order_of_the_list_from_one_socket() {
    let eyepop = FakeEyePop::answering([exchanged()]);
    let mut pipeline = FakePipeline::new();
    let run = running_list(&pipeline, &eyepop, dog_and_cat());
    let mut server = socket_with_pop(&mut pipeline).await;
    let dog_id = photo_id(&mut server, DOG).await;
    let cat_id = photo_id(&mut server, CAT).await;

    answer(&mut server, &cat_id, 2).await;
    answer(&mut server, &dog_id, 1).await;
    let results = run.await.unwrap().unwrap();

    assert_eq!([dog_id, cat_id], ["photo-1", "photo-2"]);
    let addresses: Vec<_> = results.iter().map(address_of).collect();
    assert_eq!(addresses, [Some(DOG), Some(CAT)]);
    assert_eq!(seconds_of(&results), [Some(1.0), Some(2.0)]);
    assert_eq!(server.command().await["type"], "quit");
    assert!(pipeline.opened.try_recv().is_err());
}

#[tokio::test]
async fn a_failed_item_gives_a_result_with_its_error_and_the_list_end_sums_the_others() {
    let eyepop = FakeEyePop::answering([exchanged()]);
    let mut pipeline = FakePipeline::new();
    let photos = vec![Photo::url(DOG), Photo::file("missing.jpg")];
    let mut run = pipeline.client(&eyepop).run("eyepop.person", photos);
    let reading = tokio::spawn(async move {
        let mut events = Vec::new();
        while let Some(event) = run.next().await {
            events.push(event.unwrap());
        }
        events
    });
    let mut server = socket_with_pop(&mut pipeline).await;
    let dog_id = photo_id(&mut server, DOG).await;

    answer(&mut server, &dog_id, 1).await;
    let events = reading.await.unwrap();

    let failed: Vec<_> = events
        .iter()
        .filter_map(|event| match event {
            RunEvent::Result(result) => {
                let code = result.error.as_ref()?.code.clone();
                Some((code, result.predictions.len()))
            }
            _ => None,
        })
        .collect();
    assert_eq!(failed, [(ErrorCode::FileUnreadable, 0)]);
    let ended = matches!(
        events.last(),
        Some(RunEvent::End(end)) if end.reason == RunEndReason::Eos && end.compute_units == 1.0
    );
    assert!(ended, "{events:?}");
}

#[tokio::test(start_paused = true)]
async fn a_photo_refused_as_queue_full_is_sent_again_once_another_finishes() {
    let eyepop = FakeEyePop::answering([exchanged()]);
    let mut pipeline = FakePipeline::new();
    let run = running_list(&pipeline, &eyepop, dog_and_cat());
    let mut server = socket_with_pop(&mut pipeline).await;
    let dog_id = photo_id(&mut server, DOG).await;
    let cat_id = photo_id(&mut server, CAT).await;

    let queue_full = json!({ "type": "error", "error": "queue_full" });
    send_for(&mut server, &cat_id, queue_full).await;
    // Nothing is sent while the other photo is still on the socket.
    let early = timeout(Duration::from_secs(1), server.command()).await;
    answer(&mut server, &dog_id, 1).await;
    let resent_id = photo_id(&mut server, CAT).await;
    answer(&mut server, &resent_id, 2).await;
    let results = run.await.unwrap().unwrap();

    assert!(early.is_err(), "{early:?}");
    assert_eq!(resent_id, "photo-3");
    assert_eq!(seconds_of(&results), [Some(1.0), Some(2.0)]);
}

#[tokio::test]
async fn a_refusal_that_no_item_could_survive_fails_the_whole_list() {
    let eyepop = FakeEyePop::answering([exchanged()]);
    let mut pipeline = FakePipeline::new();
    let run = running_list(&pipeline, &eyepop, dog_and_cat());
    let mut server = socket_with_pop(&mut pipeline).await;
    let dog_id = photo_id(&mut server, DOG).await;
    photo_id(&mut server, CAT).await;

    let refusal = json!({ "type": "error", "error": "ability_unavailable" });
    send_for(&mut server, &dog_id, refusal).await;

    let failure = run.await.unwrap().unwrap_err();
    assert_eq!(failure.code, ErrorCode::AbilityUnavailable);
    let stopped = server.command().await;
    assert_eq!(stopped, json!({ "type": "stopSource", "id": "photo-2" }));
}

#[tokio::test(start_paused = true)]
async fn a_dropped_connection_resends_only_the_unfinished_photos() {
    let eyepop = FakeEyePop::answering([exchanged()]);
    let mut pipeline = FakePipeline::new();
    let run = running_list(&pipeline, &eyepop, dog_and_cat());
    let mut server = socket_with_pop(&mut pipeline).await;
    let dog_id = photo_id(&mut server, DOG).await;
    let cat_id = photo_id(&mut server, CAT).await;
    answer(&mut server, &dog_id, 1).await;
    let unfinished = json!({ "type": "prediction", "prediction": { "seconds": 9 } });
    send_for(&mut server, &cat_id, unfinished).await;

    server.close("pipeline_stopped").await;
    let mut reconnected = socket_with_pop(&mut pipeline).await;
    let resent_id = photo_id(&mut reconnected, CAT).await;
    answer(&mut reconnected, &resent_id, 2).await;
    let results = run.await.unwrap().unwrap();

    assert_eq!(seconds_of(&results), [Some(1.0), Some(2.0)]);
    assert_eq!(results[1].predictions.len(), 1);
    assert_eq!(reconnected.command().await["type"], "quit");
}

#[tokio::test(start_paused = true)]
async fn a_photo_lost_after_a_long_wait_in_line_is_still_sent_again() {
    let eyepop = FakeEyePop::answering([exchanged()]);
    let mut pipeline = FakePipeline::new();
    let run = running_list(&pipeline, &eyepop, vec![Photo::url(DOG)]);
    let mut server = socket_with_pop(&mut pipeline).await;
    let dog_id = photo_id(&mut server, DOG).await;
    send_for(&mut server, &dog_id, json!({ "type": "result" })).await;
    // Longer than the whole timeout, with the heartbeats answered.
    for _ in 0..3 {
        let _ = timeout(Duration::from_secs(500), server.command()).await;
    }

    server.close("pipeline_stopped").await;
    let mut reconnected = socket_with_pop(&mut pipeline).await;
    let resent_id = photo_id(&mut reconnected, DOG).await;
    answer(&mut reconnected, &resent_id, 1).await;

    let results = run.await.unwrap().unwrap();
    assert!(results[0].error.is_none(), "{results:?}");
}

#[tokio::test]
async fn a_list_of_many_photos_has_only_a_few_of_its_files_open_or_in_memory() {
    let eyepop = FakeEyePop::answering([exchanged()]);
    let mut pipeline = FakePipeline::new();
    let photos = vec![Photo::file("photos/dog.jpg"); 100];
    let _run = running_list(&pipeline, &eyepop, photos);
    let _server = socket_with_pop(&mut pipeline).await;

    // The server reads no photo, so the socket has room for only a few.
    for _ in 0..2000 {
        tokio::task::yield_now().await;
    }

    assert!(eyepop.opened_files() < 20, "{}", eyepop.opened_files());
}

#[tokio::test(start_paused = true)]
async fn a_list_goes_on_while_the_app_is_not_reading_it() {
    let eyepop = FakeEyePop::answering([exchanged()]);
    let mut pipeline = FakePipeline::new();
    let mut run = pipeline.client(&eyepop).run("eyepop.person", dog_and_cat());
    let reading = tokio::spawn(async move {
        run.next().await;
        run
    });
    let mut server = socket_with_pop(&mut pipeline).await;
    let dog_id = photo_id(&mut server, DOG).await;
    let cat_id = photo_id(&mut server, CAT).await;
    let warming = json!({ "type": "status", "state": "warming" });
    send_for(&mut server, &dog_id, warming.clone()).await;
    let mut run = reading.await.unwrap();

    // More than the socket holds for a photo, and longer than a try.
    for _ in 0..25 {
        send_for(&mut server, &dog_id, warming.clone()).await;
    }
    answer(&mut server, &cat_id, 2).await;
    let while_away = timeout(Duration::from_secs(500), server.command()).await;
    answer(&mut server, &dog_id, 1).await;

    assert!(while_away.is_err(), "{while_away:?}");
    let mut result_count = 0;
    while let Some(event) = run.next().await {
        result_count += usize::from(matches!(event, Ok(RunEvent::Result(_))));
    }
    assert_eq!(result_count, 2);
}

#[tokio::test]
async fn a_list_closed_with_its_pipeline_stops_its_photos_and_ends_with_the_units_so_far() {
    let eyepop = FakeEyePop::answering([exchanged()]);
    let mut server_side = FakePipeline::new();
    let pipeline = server_side.client(&eyepop).connect("eyepop.person");
    let mut run = pipeline.run(dog_and_cat());
    let reading = tokio::spawn(async move {
        run.next().await;
        run
    });
    let mut server = socket_with_pop(&mut server_side).await;
    let dog_id = photo_id(&mut server, DOG).await;
    photo_id(&mut server, CAT).await;
    answer(&mut server, &dog_id, 1).await;
    let mut run = reading.await.unwrap();

    drop(pipeline);

    let last = run.next().await;
    let ended = matches!(
        &last,
        Some(Ok(RunEvent::End(end))) if end.reason == RunEndReason::Stopped && end.compute_units == 1.0
    );
    assert!(ended, "{last:?}");
    let stopped = server.command().await;
    assert_eq!(stopped, json!({ "type": "stopSource", "id": "photo-2" }));
    assert_eq!(server.command().await["type"], "quit");
}

#[tokio::test]
async fn awaiting_a_list_whose_pipeline_is_dropped_throws_stopped() {
    let eyepop = FakeEyePop::answering([exchanged()]);
    let mut server_side = FakePipeline::new();
    let pipeline = server_side.client(&eyepop).connect("eyepop.person");
    let run = pipeline.run(dog_and_cat());
    let running = tokio::spawn(async move { run.await });
    let _server = socket_with_pop(&mut server_side).await;

    drop(pipeline);

    let failure = running.await.unwrap().unwrap_err();
    assert_eq!(failure.code, ErrorCode::Stopped);
}

#[tokio::test]
async fn a_photo_of_a_list_that_ends_early_keeps_its_media_id() {
    let eyepop = FakeEyePop::answering([exchanged()]);
    let mut pipeline = FakePipeline::new();
    let run = running_list(&pipeline, &eyepop, vec![Photo::url(DOG)]);
    let mut server = socket_with_pop(&mut pipeline).await;
    let dog_id = photo_id(&mut server, DOG).await;

    let start = json!({ "type": "start", "mediaId": "recorded" });
    send_for(&mut server, &dog_id, start).await;
    let end = json!({ "type": "end", "reason": "preempted" });
    send_for(&mut server, &dog_id, end).await;
    let results = run.await.unwrap().unwrap();

    let code = results[0]
        .error
        .as_ref()
        .map(|failure| failure.code.clone());
    assert_eq!(code, Some(ErrorCode::Stopped));
    assert_eq!(results[0].media_id.as_deref(), Some("recorded"));
}

#[tokio::test]
async fn the_next_photo_of_a_list_is_not_read_until_the_one_before_has_left() {
    let eyepop = FakeEyePop::answering([exchanged()]);
    let mut pipeline = FakePipeline::new();
    let big_photo = Photo::bytes(vec![0; 100 * 1024]);
    let photos = vec![big_photo, Photo::file("photos/dog.jpg")];
    let _run = running_list(&pipeline, &eyepop, photos);
    let _server = socket_with_pop(&mut pipeline).await;

    // The server reads no photo, so the first one cannot leave.
    for _ in 0..2000 {
        tokio::task::yield_now().await;
    }

    assert_eq!(eyepop.opened_files(), 0);
}

#[tokio::test]
async fn results_the_app_has_not_read_yet_outlive_their_pipeline() {
    let eyepop = FakeEyePop::answering([exchanged()]);
    let mut server_side = FakePipeline::new();
    let pipeline = server_side.client(&eyepop).connect("eyepop.person");
    let mut run = pipeline.run(vec![Photo::url(DOG); 4]);
    let reading = tokio::spawn(async move {
        let first = run.next().await;
        (first, run)
    });
    let mut server = socket_with_pop(&mut server_side).await;
    let mut ids = Vec::new();
    for _ in 0..4 {
        ids.push(photo_id(&mut server, DOG).await);
    }
    for (seconds, id) in (1..).zip(&ids[..3]) {
        answer(&mut server, id, seconds).await;
    }
    let (first, mut run) = reading.await.unwrap();
    // A pong says that all before it was read.
    let _ = timeout(Duration::from_millis(100), server.command()).await;

    drop(pipeline);
    let stopped = server.command().await;

    assert_eq!(stopped, json!({ "type": "stopSource", "id": "photo-4" }));
    let mut events = vec![first.unwrap().unwrap()];
    while let Some(event) = run.next().await {
        events.push(event.unwrap());
    }
    let seconds: Vec<_> = events
        .iter()
        .filter_map(|event| match event {
            RunEvent::Result(result) => result.predictions[0].seconds,
            _ => None,
        })
        .collect();
    assert_eq!(seconds, [1.0, 2.0, 3.0]);
    let ended = matches!(
        events.last(),
        Some(RunEvent::End(end)) if end.reason == RunEndReason::Stopped && end.compute_units == 3.0
    );
    assert!(ended, "{events:?}");
}

#[tokio::test(start_paused = true)]
async fn the_result_of_a_photo_behind_an_unread_status_outlives_its_pipeline() {
    let busy = (503, json!({ "error": "overloaded" }));
    let eyepop = FakeEyePop::answering([exchanged(), busy, found_nothing()]);
    let pipeline = eyepop.client(with_key()).connect("eyepop.person");
    let mut run = pipeline.run(Photo::bytes("cat"));
    assert!(run.next().now_or_never().is_none());
    // The app is away while the photo is tried again and answered.
    sleep(Duration::from_secs(60)).await;

    drop(pipeline);

    let mut results = 0;
    while let Some(event) = run.next().await {
        results += usize::from(matches!(event, Ok(RunEvent::Result(_))));
    }
    assert_eq!(results, 1);
}

#[tokio::test(start_paused = true)]
async fn a_photo_that_finished_before_another_left_for_the_server_is_no_new_room() {
    let eyepop = FakeEyePop::answering([exchanged()]);
    let mut pipeline = FakePipeline::new();
    // Long enough that the dog's end is read while it is still being sent.
    let big_photo = Photo::bytes(vec![0; 4 * 1024 * 1024]);
    let photos = vec![Photo::url(DOG), big_photo, Photo::url(CAT)];
    let run = running_list(&pipeline, &eyepop, photos);
    let mut server = socket_with_pop(&mut pipeline).await;
    let dog_id = photo_id(&mut server, DOG).await;
    answer(&mut server, &dog_id, 1).await;
    let (big, _) = set_source(&mut server).await;
    let big_id = big["id"].as_str().unwrap().to_owned();
    let cat_id = photo_id(&mut server, CAT).await;

    let queue_full = json!({ "type": "error", "error": "queue_full" });
    send_for(&mut server, &cat_id, queue_full).await;
    let early = timeout(Duration::from_secs(1), server.command()).await;
    assert!(early.is_err(), "{early:?}");
    answer(&mut server, &big_id, 2).await;
    let resent_id = photo_id(&mut server, CAT).await;
    answer(&mut server, &resent_id, 3).await;

    run.await.unwrap().unwrap();
}

#[tokio::test(start_paused = true)]
async fn photos_still_waiting_their_turn_when_the_connection_drops_are_not_counted_as_failed() {
    let eyepop = FakeEyePop::answering([exchanged()]);
    let mut pipeline = FakePipeline::new();
    let big_photo = Photo::bytes(vec![0; 1024 * 1024]);
    let mut photos = vec![big_photo];
    photos.extend(vec![Photo::url(DOG); 5]);
    let mut run = pipeline.client(&eyepop).run("eyepop.person", photos);
    let reading = tokio::spawn(async move {
        let mut retries = 0;
        while let Some(event) = run.next().await {
            retries += usize::from(matches!(
                event.unwrap(),
                RunEvent::Status(status) if status.state == StatusState::Retrying
            ));
        }
        retries
    });
    // The server reads nothing of the big photo, so the others wait, and then it is gone.
    let server = socket_with_pop(&mut pipeline).await;
    sleep(Duration::from_secs(1)).await;
    drop(server);

    let mut reconnected = socket_with_pop(&mut pipeline).await;
    for _ in 0..6 {
        let (command, _) = set_source(&mut reconnected).await;
        let id = command["id"].as_str().unwrap().to_owned();
        answer(&mut reconnected, &id, 1).await;
    }

    assert_eq!(reading.await.unwrap(), 1);
}

/// An EyePop that renews its token during the longer waits.
fn renewing() -> FakeEyePop {
    FakeEyePop::answering(std::array::from_fn::<_, 1000, _>(|_| exchanged()))
}

/// How long a list takes to end, and how often it opens a socket, once its socket is lost while
/// `unsent` photos wait behind a big one, and every later socket fails as `refusal` says.
async fn ending_after_a_lost_socket(
    eyepop: FakeEyePop,
    unsent: usize,
    refusal: Option<(u16, Option<u32>)>,
) -> (Duration, usize) {
    let (mut pipeline, later_openings) = FakePipeline::failing_all_but_the_first(refusal);
    let mut photos = vec![Photo::bytes(vec![0; 1024 * 1024])];
    photos.extend(vec![Photo::url(DOG); unsent]);
    let run = running_list(&pipeline, &eyepop, photos);
    let server = socket_with_pop(&mut pipeline).await;
    sleep(Duration::from_secs(1)).await;
    let lost_at = Instant::now();
    drop(server);

    let results = run.await.unwrap().unwrap();

    assert_eq!(results.len(), unsent + 1);
    assert!(results.iter().all(|result| result.error.is_some()));
    (lost_at.elapsed(), later_openings.load(Ordering::SeqCst))
}

async fn assert_unsent_photos_add_no_time(refusal: Option<(u16, Option<u32>)>) {
    let (alone, openings_alone) = ending_after_a_lost_socket(renewing(), 0, refusal).await;

    let (together, openings) = ending_after_a_lost_socket(renewing(), 200, refusal).await;

    assert!(
        together <= alone + Duration::from_secs(2),
        "{together:?} after {openings} openings, alone {alone:?} after {openings_alone}"
    );
    assert!(
        openings <= 2 * openings_alone,
        "{openings}, alone {openings_alone}"
    );
}

#[tokio::test(start_paused = true)]
async fn a_list_whose_new_socket_is_refused_for_good_ends_as_soon_as_one_photo_would() {
    assert_unsent_photos_add_no_time(Some((404, None))).await;
}

#[tokio::test(start_paused = true)]
async fn a_list_whose_new_socket_is_refused_for_now_ends_as_soon_as_one_photo_would() {
    assert_unsent_photos_add_no_time(Some((503, Some(1)))).await;
}

#[tokio::test(start_paused = true)]
async fn a_list_told_to_wait_past_its_deadline_ends_as_soon_as_one_photo_would() {
    assert_unsent_photos_add_no_time(Some((429, Some(3600)))).await;
}

#[tokio::test(start_paused = true)]
async fn a_list_whose_new_socket_never_opens_ends_as_soon_as_one_photo_would() {
    assert_unsent_photos_add_no_time(None).await;
}

async fn assert_unsent_photos_add_few_openings(refusal: Option<(u16, Option<u32>)>) {
    let varied = || renewing().with_varied_jitter();
    let (_, openings_alone) = ending_after_a_lost_socket(varied(), 0, refusal).await;

    let (_, openings) = ending_after_a_lost_socket(varied(), 200, refusal).await;

    assert!(
        openings <= 2 * openings_alone,
        "{openings}, alone {openings_alone}"
    );
}

#[tokio::test(start_paused = true)]
async fn photos_out_of_step_open_about_as_often_as_one_when_told_to_wait() {
    assert_unsent_photos_add_few_openings(Some((503, Some(1)))).await;
}

#[tokio::test(start_paused = true)]
async fn photos_out_of_step_open_about_as_often_as_one_when_told_nothing() {
    assert_unsent_photos_add_few_openings(Some((503, None))).await;
}

#[tokio::test(start_paused = true)]
async fn each_dropped_socket_costs_only_the_photo_being_sent_a_try() {
    let eyepop = FakeEyePop::answering([exchanged()]);
    let mut pipeline = FakePipeline::new();
    // Too big for the pipe, so one photo at a time is on its way.
    let photos = vec![Photo::bytes(vec![0; 64 * 1024]); 21];
    let mut run = pipeline.client(&eyepop).run("eyepop.person", photos);
    let retries = Arc::new(AtomicUsize::new(0));
    let counted = retries.clone();
    let reading = tokio::spawn(async move {
        while let Some(event) = run.next().await {
            if matches!(
                event.unwrap(),
                RunEvent::Status(status) if status.state == StatusState::Retrying
            ) {
                counted.fetch_add(1, Ordering::SeqCst);
            }
        }
    });
    let mut retries_by_drop = Vec::new();
    for _ in 0..3 {
        let server = socket_with_pop(&mut pipeline).await;
        retries_by_drop.push(retries.load(Ordering::SeqCst));
        sleep(Duration::from_secs(1)).await;
        drop(server);
    }

    let mut server = socket_with_pop(&mut pipeline).await;
    retries_by_drop.push(retries.load(Ordering::SeqCst));
    for _ in 0..21 {
        let (command, _) = set_source(&mut server).await;
        let id = command["id"].as_str().unwrap().to_owned();
        answer(&mut server, &id, 1).await;
    }
    reading.await.unwrap();

    let by_drop: Vec<_> = retries_by_drop.windows(2).map(|at| at[1] - at[0]).collect();
    assert_eq!(by_drop, [1, 1, 1]);
}

#[tokio::test(start_paused = true)]
async fn sockets_that_close_before_a_photo_is_sent_are_opened_ever_less_often_until_it_gives_up() {
    let mut pipeline = FakePipeline::new();
    let mut run = running_list(&pipeline, &renewing(), vec![Photo::url(DOG); 20]);
    let mut openings = 0;

    let results = loop {
        tokio::select! {
            results = &mut run => break results,
            server = socket_with_pop(&mut pipeline) => {
                drop(server);
                openings += 1;
                assert!(openings < 100, "no end to the openings");
            }
        }
    };

    let failures = results
        .unwrap()
        .unwrap()
        .into_iter()
        .map(|result| result.error);
    let lost = failures.filter(|failure| {
        failure
            .as_ref()
            .is_some_and(|failure| failure.code == ErrorCode::ConnectionFailed)
    });
    assert_eq!(lost.count(), 20);
}

/// Runs three photos until one has ended and the socket is lost, with every later Pop refused as
/// `queue_full`.
async fn results_when_each_later_pop_finds_the_queue_full() -> Vec<crate::Result> {
    let mut pipeline = FakePipeline::new();
    let run = running_list(&pipeline, &renewing(), vec![Photo::url(DOG); 3]);
    let mut server = socket_with_pop(&mut pipeline).await;
    let first_id = photo_id(&mut server, DOG).await;
    for _ in 0..2 {
        photo_id(&mut server, DOG).await;
    }
    answer(&mut server, &first_id, 1).await;
    sleep(Duration::from_millis(100)).await;
    drop(server);

    let mut run = run;
    loop {
        tokio::select! {
            results = &mut run => return results.unwrap().unwrap(),
            mut refusing = pipeline.next_socket() => {
                refusing.command().await;
                let queue_full = json!({ "type": "error", "error": "queue_full" });
                send_for(&mut refusing, "pop", queue_full).await;
            }
        }
    }
}

/// A photo that waits for room without ever pausing would hang the test, so it runs on a thread
/// of its own that the test gives up on.
#[test]
fn a_photo_that_was_never_sent_does_not_wait_for_room() {
    let (ended, outcome) = std::sync::mpsc::channel();
    std::thread::spawn(move || {
        let runtime = tokio::runtime::Builder::new_current_thread()
            .enable_all()
            .start_paused(true)
            .build()
            .unwrap();
        let results = runtime.block_on(results_when_each_later_pop_finds_the_queue_full());
        ended.send(results).unwrap();
    });

    let results = outcome.recv_timeout(Duration::from_secs(20)).unwrap();

    let codes: Vec<_> = results
        .into_iter()
        .map(|result| result.error.map(|failure| failure.code))
        .collect();
    let refused = Some(ErrorCode::QueueFull);
    assert_eq!(codes, [None, refused.clone(), refused]);
}

#[tokio::test(start_paused = true)]
async fn every_unit_the_end_of_a_dropped_pipeline_counts_has_its_result() {
    let eyepop = FakeEyePop::answering([exchanged()]);
    let mut server_side = FakePipeline::with_room_for_a_burst();
    let pipeline = server_side.client(&eyepop).connect("eyepop.person");
    // More than one task may hand on without yielding.
    let mut run = pipeline.run(vec![Photo::url(DOG); 150]);
    assert!(run.next().now_or_never().is_none());
    let mut server = socket_with_pop(&mut server_side).await;
    let mut ids = Vec::new();
    for _ in 0..150 {
        ids.push(photo_id(&mut server, DOG).await);
    }
    // One message more than its end makes the task run out of turns as it hands a result on.
    server
        .offer(json!({ "type": "result", "id": ids[0] }))
        .await;
    for id in &ids {
        let end = json!({ "type": "end", "id": id, "reason": "eos", "milliComputeUnits": 1000 });
        server.offer(end).await;
    }

    drop(pipeline);
    let (mut of_results, mut of_end) = (0.0, 0.0);
    while let Some(event) = run.next().await {
        match event.unwrap() {
            RunEvent::Result(result) => of_results += result.compute_units,
            RunEvent::End(end) => of_end = end.compute_units,
            _ => {}
        }
    }

    assert_eq!(of_results, of_end);
}

#[tokio::test(start_paused = true)]
async fn a_photo_whose_socket_is_lost_while_its_file_is_read_is_not_counted_as_failed() {
    let eyepop = FakeEyePop::answering([exchanged()]);
    let mut pipeline = FakePipeline::new();
    let photos = vec![Photo::url(DOG), Photo::file("photos/slow.jpg")];
    let mut run = pipeline.client(&eyepop).run("eyepop.person", photos);
    let reading = tokio::spawn(async move {
        let mut retries = 0;
        while let Some(event) = run.next().await {
            retries += usize::from(matches!(
                event.unwrap(),
                RunEvent::Status(status) if status.state == StatusState::Retrying
            ));
        }
        retries
    });
    let mut server = socket_with_pop(&mut pipeline).await;
    photo_id(&mut server, DOG).await;
    sleep(Duration::from_secs(1)).await;
    drop(server);

    let mut reconnected = socket_with_pop(&mut pipeline).await;
    for _ in 0..2 {
        let (command, _) = set_source(&mut reconnected).await;
        let id = command["id"].as_str().unwrap().to_owned();
        answer(&mut reconnected, &id, 1).await;
    }

    assert_eq!(reading.await.unwrap(), 1);
}
