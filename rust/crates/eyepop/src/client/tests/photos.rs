use std::time::Duration;

use futures_util::StreamExt;
use serde_json::{Value, json};
use tokio::task::JoinHandle;
use tokio::time::timeout;
use tokio_tungstenite::tungstenite::Message;

use super::streaming::{FakePipeline, ServerSocket};
use super::{FakeEyePop, exchanged, found_nothing, with_key};
use crate::{Error, ErrorCode, Photo, Source, SourceOptions};

const DOG: &str = "https://example.com/dog.jpg";
const CAT: &str = "https://example.com/cat.jpg";

/// A `setSource` and the bytes that came with it, if any.
async fn set_source(server: &mut ServerSocket) -> (Value, Vec<u8>) {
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

async fn socket_with_pop(pipeline: &mut FakePipeline) -> ServerSocket {
    let mut server = pipeline.next_socket().await;
    let set_pop = server.command().await;
    assert_eq!(set_pop["type"], "setPop");
    server.send(json!({ "type": "result", "id": "pop" })).await;
    server
}

async fn send_for(server: &mut ServerSocket, id: &str, mut message: Value) {
    message["id"] = id.into();
    server.send(message).await;
}

async fn answer(server: &mut ServerSocket, id: &str, seconds: u32) {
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
