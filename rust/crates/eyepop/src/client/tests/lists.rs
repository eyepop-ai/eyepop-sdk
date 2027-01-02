use std::time::Duration;

use futures_util::{FutureExt, StreamExt};
use serde_json::{Value, json};
use tokio::task::JoinHandle;
use tokio::time::{sleep, timeout};

use super::photos::{answer, send_for, set_source, socket_with_pop};
use super::streaming::{FakePipeline, ServerSocket, events_of};
use super::{FakeEyePop, exchanged, with_key};
use crate::{ErrorCode, Media, Photo, Run, RunEndReason, RunEvent, Source, SourceOptions};

const DOG: &str = "https://example.com/dog.jpg";
const FRONT: &str = "rtsp://front-door";
const BACK: &str = "rtsp://back-door";

type Events = Vec<Result<RunEvent, ErrorCode>>;

/// The sockets of a list open in no set order, so each is told by what it is asked to play.
async fn sockets_of(
    pipeline: &mut FakePipeline,
    addresses: [&str; 2],
) -> [(ServerSocket, String); 2] {
    let mut sockets = Vec::new();
    for _ in addresses {
        let mut server = socket_with_pop(pipeline).await;
        let (command, _) = set_source(&mut server).await;
        sockets.push((command["url"].clone(), server, command["id"].clone()));
    }
    addresses.map(|address| {
        let found = sockets.iter().position(|(url, ..)| url == address);
        let (_, server, id) = sockets.remove(found.unwrap());
        (server, id.as_str().unwrap().to_owned())
    })
}

async fn end(server: &mut ServerSocket, id: &str, mut message: Value) {
    message["type"] = "end".into();
    send_for(server, id, message).await;
}

fn results_of(events: &Events) -> impl Iterator<Item = &crate::Result> {
    events.iter().filter_map(|event| match event {
        Ok(RunEvent::Result(result)) => Some(result),
        _ => None,
    })
}

fn address_of(source: &Source) -> Option<&str> {
    match source {
        Source::Photo(photo) => photo.address(),
        Source::Media(media) => media.address(),
    }
}

fn failures_of(events: &Events) -> Vec<(Option<&str>, ErrorCode)> {
    results_of(events)
        .filter_map(|result| {
            let code = result.error.as_ref()?.code.clone();
            Some((address_of(&result.source), code))
        })
        .collect()
}

#[tokio::test]
async fn a_bad_source_of_a_list_does_not_stop_the_others_and_the_end_waits_for_all() {
    let eyepop = FakeEyePop::answering([exchanged()]);
    let mut pipeline = FakePipeline::new();
    let sources = vec![FRONT, BACK];
    let run = pipeline.run(&eyepop, sources);
    let reading = tokio::spawn(events_of(run));
    let [(mut front, front_id), (mut back, back_id)] =
        sockets_of(&mut pipeline, [FRONT, BACK]).await;

    end(&mut front, &front_id, json!({ "reason": "error" })).await;
    answer(&mut back, &back_id, 1).await;
    let events = reading.await.unwrap();

    assert_eq!(
        failures_of(&events),
        [(Some(FRONT), ErrorCode::SourceFailed)]
    );
    assert_eq!(results_of(&events).count(), 2);
    let ends: Vec<_> = events
        .iter()
        .filter(|event| matches!(event, Ok(RunEvent::End(_))))
        .collect();
    assert_eq!(ends.len(), 1);
    assert!(matches!(events.last(), Some(Ok(RunEvent::End(_)))));
}

#[tokio::test]
async fn the_socket_of_the_photos_quits_while_a_camera_still_plays() {
    let eyepop = FakeEyePop::answering([exchanged()]);
    let mut pipeline = FakePipeline::new();
    let sources = vec![
        Source::from(Photo::url(DOG)),
        Source::from(Media::url(FRONT)),
    ];
    let run = pipeline.run(&eyepop, sources);
    tokio::spawn(events_of(run));
    let [(mut photos, dog_id), _camera] = sockets_of(&mut pipeline, [DOG, FRONT]).await;

    answer(&mut photos, &dog_id, 1).await;

    assert_eq!(photos.command().await["type"], "quit");
}

#[tokio::test]
async fn the_end_of_a_list_sums_the_frames_skipped_of_its_livestreams() {
    let eyepop = FakeEyePop::answering([exchanged()]);
    let mut pipeline = FakePipeline::new();
    let run = pipeline.run(&eyepop, vec![FRONT, BACK]);
    let reading = tokio::spawn(events_of(run));
    let [(mut front, front_id), (mut back, back_id)] =
        sockets_of(&mut pipeline, [FRONT, BACK]).await;

    let first = json!({ "reason": "eos", "droppedFrames": 2, "milliComputeUnits": 500 });
    end(&mut front, &front_id, first).await;
    let second = json!({ "reason": "eos", "droppedFrames": 3, "milliComputeUnits": 250 });
    end(&mut back, &back_id, second).await;
    let events = reading.await.unwrap();

    let totals = match events.last() {
        Some(Ok(RunEvent::End(end))) => Some((end.dropped_frames, end.compute_units)),
        _ => None,
    };
    assert_eq!(totals, Some((Some(5), 0.75)), "{events:?}");
}

#[tokio::test]
async fn a_livestream_of_a_list_that_fails_keeps_its_media_id_and_its_skipped_frames() {
    let eyepop = FakeEyePop::answering([exchanged()]);
    let mut pipeline = FakePipeline::new();
    let mut camera = Media::url(FRONT);
    camera.options = SourceOptions {
        media_cache_seconds: Some(60),
        ..SourceOptions::default()
    };
    let run = pipeline.run(&eyepop, vec![camera]);
    let reading = tokio::spawn(events_of(run));
    let mut server = socket_with_pop(&mut pipeline).await;
    set_source(&mut server).await;

    let start = json!({ "type": "start", "mediaId": "recorded" });
    send_for(&mut server, "source-1", start).await;
    let failed = json!({ "reason": "error", "droppedFrames": 4 });
    end(&mut server, "source-1", failed).await;
    let events = reading.await.unwrap();

    let media_ids: Vec<_> = results_of(&events)
        .map(|result| result.media_id.as_deref())
        .collect();
    assert_eq!(media_ids, [Some("recorded")]);
    let dropped_frames = match events.last() {
        Some(Ok(RunEvent::End(end))) => end.dropped_frames,
        _ => None,
    };
    assert_eq!(dropped_frames, Some(4), "{events:?}");
}

#[tokio::test]
async fn a_media_preempted_before_any_result_fails_its_item_as_stopped() {
    let eyepop = FakeEyePop::answering([exchanged()]);
    let mut pipeline = FakePipeline::new();
    let run = pipeline.run(&eyepop, vec![FRONT]);
    let reading = tokio::spawn(events_of(run));
    let mut server = socket_with_pop(&mut pipeline).await;
    set_source(&mut server).await;

    end(&mut server, "source-1", json!({ "reason": "preempted" })).await;
    let events = reading.await.unwrap();

    assert_eq!(failures_of(&events), [(Some(FRONT), ErrorCode::Stopped)]);
}

#[tokio::test]
async fn a_media_stopped_before_any_result_fails_its_item_as_stopped() {
    let eyepop = FakeEyePop::answering([exchanged()]);
    let mut pipeline = FakePipeline::new();
    let run = pipeline.run(&eyepop, vec![FRONT]);
    let reading = tokio::spawn(events_of(run));
    let mut server = socket_with_pop(&mut pipeline).await;
    set_source(&mut server).await;

    end(&mut server, "source-1", json!({ "reason": "stopped" })).await;
    let events = reading.await.unwrap();

    assert_eq!(failures_of(&events), [(Some(FRONT), ErrorCode::Stopped)]);
}

#[tokio::test]
async fn a_list_of_cameras_closed_with_its_pipeline_ends_with_the_units_they_used() {
    let eyepop = FakeEyePop::answering([exchanged()]);
    let mut server_side = FakePipeline::new();
    let pipeline = server_side.client(&eyepop).connect("eyepop.person");
    let mut run = pipeline.run(vec![FRONT]);
    let reading = tokio::spawn(async move {
        run.next().await;
        run
    });
    let mut server = socket_with_pop(&mut server_side).await;
    set_source(&mut server).await;
    let usage = json!({ "type": "usage", "milliComputeUnits": 500 });
    send_for(&mut server, "source-1", usage).await;
    let prediction = json!({ "type": "prediction", "prediction": {} });
    send_for(&mut server, "source-1", prediction).await;
    let mut run = reading.await.unwrap();

    drop(pipeline);
    let last = timeout(Duration::from_secs(10), run.next()).await.unwrap();

    let units = match last {
        Some(Ok(RunEvent::End(end))) if end.reason == RunEndReason::Stopped => {
            Some(end.compute_units)
        }
        _ => None,
    };
    assert_eq!(units, Some(0.5));
}

#[tokio::test]
async fn a_list_without_an_api_key_fails_as_a_whole() {
    let eyepop = FakeEyePop::default();
    let client = eyepop.client(crate::Config {
        api_key: None,
        ..with_key()
    });

    let failure = client
        .run("eyepop.person", vec![Photo::url(DOG)])
        .await
        .unwrap_err();

    assert_eq!(failure.code, ErrorCode::MissingApiKey);
}

#[tokio::test(start_paused = true)]
async fn the_result_of_a_failed_source_outlives_its_pipeline() {
    let eyepop = FakeEyePop::answering([exchanged()]);
    let mut server_side = FakePipeline::new();
    let pipeline = server_side.client(&eyepop).connect("eyepop.person");
    let mut run = pipeline.run(vec![FRONT, BACK]);
    assert!(run.next().now_or_never().is_none());
    let [(mut front, front_id), (mut back, back_id)] =
        sockets_of(&mut server_side, [FRONT, BACK]).await;
    end(&mut front, &front_id, json!({ "reason": "error" })).await;
    end(&mut back, &back_id, json!({ "reason": "error" })).await;
    // The app is away while both fail.
    sleep(Duration::from_secs(1)).await;

    drop(pipeline);
    let events = events_of(run).await;

    assert_eq!(results_of(&events).count(), 2, "{events:?}");
}

const CAT: &str = "https://example.com/cat.jpg";

async fn refuse(server: &mut ServerSocket, id: &str) {
    let refusal = json!({ "type": "error", "error": "ability_unavailable" });
    send_for(server, id, refusal).await;
}

/// Runs photos as a list, and plays EyePop for the first `sent` of them.
async fn photos_sent(
    addresses: &[&str],
    sent: usize,
) -> (ServerSocket, JoinHandle<Vec<Option<ErrorCode>>>) {
    let eyepop = FakeEyePop::answering([exchanged()]);
    let mut pipeline = FakePipeline::new();
    let photos: Vec<_> = addresses.iter().copied().map(Photo::url).collect();
    let run = pipeline.client(&eyepop).run("eyepop.person", photos);
    let awaiting = tokio::spawn(async move {
        let results = run.await.unwrap();
        let code_of = |result: crate::Result| result.error.map(|failure| failure.code);
        results.into_iter().map(code_of).collect()
    });
    let mut server = socket_with_pop(&mut pipeline).await;
    for _ in 0..sent {
        set_source(&mut server).await;
    }
    (server, awaiting)
}

const REFUSED: Option<ErrorCode> = Some(ErrorCode::AbilityUnavailable);

#[tokio::test(start_paused = true)]
async fn a_failure_of_every_item_after_a_result_keeps_it_and_sends_no_more_photos() {
    let (mut server, awaiting) = photos_sent(&[DOG, CAT, "slow.jpg"], 2).await;

    answer(&mut server, "photo-1", 1).await;
    refuse(&mut server, "photo-2").await;
    let next_command = server.command().await;
    let codes = awaiting.await.unwrap();

    assert_eq!(next_command["type"], "quit");
    assert_eq!(codes, [None, REFUSED, REFUSED]);
}

#[tokio::test(start_paused = true)]
async fn a_photo_not_sent_gets_the_first_failure_of_the_list() {
    let (mut server, awaiting) = photos_sent(&[DOG, CAT, DOG, "slow.jpg"], 3).await;

    answer(&mut server, "photo-1", 1).await;
    refuse(&mut server, "photo-2").await;
    let forbidden = json!({ "type": "error", "error": "forbidden" });
    send_for(&mut server, "photo-3", forbidden).await;
    let codes = awaiting.await.unwrap();

    assert_eq!(codes[3], REFUSED);
}

#[tokio::test(start_paused = true)]
async fn a_photo_already_sent_ends_as_it_ends_after_a_failure_of_every_item() {
    let (mut server, awaiting) = photos_sent(&[DOG, CAT, DOG], 3).await;

    answer(&mut server, "photo-1", 1).await;
    refuse(&mut server, "photo-2").await;
    sleep(Duration::from_secs(1)).await;
    answer(&mut server, "photo-3", 1).await;
    let codes = awaiting.await.unwrap();

    assert_eq!(codes, [None, REFUSED, None]);
}

#[tokio::test(start_paused = true)]
async fn a_photo_that_ended_just_before_a_failure_counts_as_a_result() {
    let (mut server, awaiting) = photos_sent(&[DOG, CAT], 2).await;

    end(&mut server, "photo-2", json!({ "reason": "eos" })).await;
    refuse(&mut server, "photo-1").await;
    let codes = awaiting.await.unwrap();

    assert_eq!(codes, [REFUSED, None]);
}

#[tokio::test(start_paused = true)]
async fn a_failed_item_is_no_result_to_keep_so_the_list_still_fails_as_a_whole() {
    let eyepop = FakeEyePop::answering([exchanged()]);
    let mut pipeline = FakePipeline::new();
    let photos = vec![Photo::file("missing.jpg"), Photo::url(DOG)];
    let run = pipeline.client(&eyepop).run("eyepop.person", photos);
    let awaiting = tokio::spawn(async move { run.await });
    let mut server = socket_with_pop(&mut pipeline).await;
    set_source(&mut server).await;

    refuse(&mut server, "photo-1").await;
    let failure = awaiting.await.unwrap().unwrap_err();

    assert_eq!(failure.code, ErrorCode::AbilityUnavailable);
}

#[tokio::test(start_paused = true)]
async fn a_livestream_goes_on_after_another_meets_a_failure_of_every_item() {
    let eyepop = FakeEyePop::answering([exchanged()]);
    let mut pipeline = FakePipeline::new();
    let run = pipeline.run(&eyepop, vec![FRONT, BACK]);
    let reading = tokio::spawn(events_of(run));
    let [(mut front, front_id), (mut back, back_id)] =
        sockets_of(&mut pipeline, [FRONT, BACK]).await;
    let prediction = json!({ "type": "prediction", "prediction": {} });

    send_for(&mut front, &front_id, prediction.clone()).await;
    sleep(Duration::from_secs(1)).await;
    refuse(&mut back, &back_id).await;
    sleep(Duration::from_secs(1)).await;
    send_for(&mut front, &front_id, prediction).await;
    end(&mut front, &front_id, json!({ "reason": "eos" })).await;
    let events = reading.await.unwrap();

    assert_eq!(
        failures_of(&events),
        [(Some(BACK), ErrorCode::AbilityUnavailable)]
    );
    assert_eq!(results_of(&events).count(), 3, "{events:?}");
    assert!(matches!(events.last(), Some(Ok(RunEvent::End(_)))));
}

#[tokio::test(start_paused = true)]
async fn a_prediction_the_app_has_not_come_to_counts_as_a_result() {
    let eyepop = FakeEyePop::answering([exchanged()]);
    let mut pipeline = FakePipeline::new();
    let mut run = pipeline.run(&eyepop, vec![FRONT, BACK]);
    assert!(run.next().now_or_never().is_none());
    let [(mut front, front_id), (mut back, back_id)] =
        sockets_of(&mut pipeline, [FRONT, BACK]).await;
    // The app is away, so the statuses are ahead of the prediction.
    for _ in 0..4 {
        let loading = json!({ "type": "status", "state": "model_loading" });
        send_for(&mut front, &front_id, loading).await;
    }
    let prediction = json!({ "type": "prediction", "prediction": {} });
    send_for(&mut front, &front_id, prediction).await;
    sleep(Duration::from_secs(1)).await;

    refuse(&mut back, &back_id).await;
    sleep(Duration::from_secs(1)).await;
    end(&mut front, &front_id, json!({ "reason": "eos" })).await;
    let events = events_of(run).await;

    assert_eq!(
        failures_of(&events),
        [(Some(BACK), ErrorCode::AbilityUnavailable)]
    );
}

#[tokio::test]
async fn every_result_of_a_mixed_list_says_its_place_in_it() {
    let eyepop = FakeEyePop::answering([exchanged()]);
    let mut pipeline = FakePipeline::new();
    let sources = vec![
        Source::from(Media::url(FRONT)),
        Source::from(Photo::url(DOG)),
        Source::from(Photo::file("missing.jpg")),
    ];
    let run = pipeline.run(&eyepop, sources);
    let reading = tokio::spawn(events_of(run));
    let [(mut camera, camera_id), (mut photos, dog_id)] =
        sockets_of(&mut pipeline, [FRONT, DOG]).await;

    let prediction = json!({ "type": "prediction", "prediction": {} });
    send_for(&mut camera, &camera_id, prediction).await;
    end(&mut camera, &camera_id, json!({ "reason": "error" })).await;
    answer(&mut photos, &dog_id, 1).await;
    let events = reading.await.unwrap();

    let mut places: Vec<_> = results_of(&events)
        .map(|result| (result.index, result.error.is_some()))
        .collect();
    places.sort();
    assert_eq!(
        places,
        [
            (Some(0), false),
            (Some(0), true),
            (Some(1), false),
            (Some(2), true)
        ]
    );
}

/// Runs a photo and a camera as a list that the app has not started to read.
async fn photo_and_camera_unread(
    pipeline: &mut FakePipeline,
) -> (Run, [(ServerSocket, String); 2]) {
    let eyepop = FakeEyePop::answering([exchanged()]);
    let sources = vec![
        Source::from(Photo::url(DOG)),
        Source::from(Media::url(FRONT)),
    ];
    let mut run = pipeline.run(&eyepop, sources);
    assert!(run.next().now_or_never().is_none());
    let sockets = sockets_of(pipeline, [DOG, FRONT]).await;
    (run, sockets)
}

fn last_failure_of(events: &Events) -> Option<&ErrorCode> {
    events.last().and_then(|last| last.as_ref().err())
}

async fn send_loading(camera: &mut ServerSocket, id: &str, times: u32) {
    for _ in 0..times {
        let loading = json!({ "type": "status", "state": "model_loading" });
        send_for(camera, id, loading).await;
    }
}

#[tokio::test(start_paused = true)]
async fn a_refusal_behind_unread_statuses_is_judged_when_it_arrives() {
    let mut pipeline = FakePipeline::new();
    let (run, [(mut photos, dog_id), (mut camera, camera_id)]) =
        photo_and_camera_unread(&mut pipeline).await;

    send_loading(&mut camera, &camera_id, 6).await;
    refuse(&mut camera, &camera_id).await;
    sleep(Duration::from_secs(1)).await;
    answer(&mut photos, &dog_id, 1).await;
    sleep(Duration::from_secs(1)).await;
    let events = events_of(run).await;

    assert_eq!(
        last_failure_of(&events),
        Some(&ErrorCode::AbilityUnavailable),
        "{events:?}"
    );
}

#[tokio::test(start_paused = true)]
async fn a_camera_refused_as_it_reconnects_is_judged_before_the_app_reads() {
    let mut pipeline = FakePipeline::new();
    let (run, [(mut photos, dog_id), (mut camera, camera_id)]) =
        photo_and_camera_unread(&mut pipeline).await;

    send_loading(&mut camera, &camera_id, 1).await;
    camera.close("going_away").await;
    let mut reconnected = pipeline.next_socket().await;
    reconnected.command().await;
    refuse(&mut reconnected, "pop").await;
    sleep(Duration::from_secs(1)).await;
    answer(&mut photos, &dog_id, 1).await;
    sleep(Duration::from_secs(1)).await;
    let events = events_of(run).await;

    assert_eq!(
        last_failure_of(&events),
        Some(&ErrorCode::AbilityUnavailable),
        "{events:?}"
    );
}

#[tokio::test(start_paused = true)]
async fn the_end_of_a_media_is_no_result_of_its_own() {
    let eyepop = FakeEyePop::answering([exchanged()]);
    let mut pipeline = FakePipeline::new();
    let run = pipeline.run(&eyepop, vec![FRONT, BACK]);
    let reading = tokio::spawn(events_of(run));
    let [(mut front, front_id), (mut back, back_id)] =
        sockets_of(&mut pipeline, [FRONT, BACK]).await;

    end(&mut front, &front_id, json!({ "reason": "eos" })).await;
    sleep(Duration::from_secs(1)).await;
    refuse(&mut back, &back_id).await;
    let events = reading.await.unwrap();

    assert_eq!(
        last_failure_of(&events),
        Some(&ErrorCode::AbilityUnavailable),
        "{events:?}"
    );
}

#[tokio::test(start_paused = true)]
async fn a_photo_not_sent_takes_the_failure_while_no_new_socket_opens() {
    let eyepop = FakeEyePop::answering([exchanged()]);
    let (mut pipeline, _) = FakePipeline::failing_all_but_the_first(Some((503, None)));
    let photos = [DOG, CAT, "slow.jpg"].map(Photo::url).to_vec();
    let run = pipeline.client(&eyepop).run("eyepop.person", photos);
    let awaiting = tokio::spawn(async move { run.await });
    let mut server = socket_with_pop(&mut pipeline).await;
    set_source(&mut server).await;
    set_source(&mut server).await;

    answer(&mut server, "photo-1", 1).await;
    refuse(&mut server, "photo-2").await;
    server.close("going_away").await;
    let mut results = awaiting.await.unwrap().unwrap();

    let last_code = results.pop().and_then(|result| result.error);
    let last_code = last_code.map(|failure| failure.code);
    assert_eq!(last_code, REFUSED);
}
