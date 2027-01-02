use std::collections::VecDeque;
use std::convert::Infallible;
use std::future::pending;
use std::io;
use std::sync::{Arc, Mutex};
use std::time::Duration;

use bytes::Bytes;
use futures_util::stream::{iter, unfold};
use http_body::Frame;
use http_body_util::{BodyExt, StreamBody};
use serde_json::json;
use tokio::io::AsyncReadExt;
use tokio::sync::mpsc;
use tokio::time::advance;

use crate::client::Dependencies;
use crate::http::{BoxFuture, Execute};
use crate::local_file::OpenFile;
use crate::protocol::PredictedObject;
use crate::{Client, Config, ErrorCode, FrameBox, FrameOptions, Recording, RecordingRange};

type Answer = http::Response<reqwest::Body>;

#[derive(Default)]
struct FakeState {
    answers: VecDeque<Answer>,
    reads: Vec<(String, String)>,
    exchanges: usize,
}

#[derive(Clone, Default)]
struct FakeEyePop {
    state: Arc<Mutex<FakeState>>,
}

impl FakeEyePop {
    fn answering(answers: impl IntoIterator<Item = Answer>) -> Self {
        let fake = Self::default();
        fake.state.lock().unwrap().answers.extend(answers);
        fake
    }

    async fn answer(self, request: reqwest::Request) -> reqwest::Result<reqwest::Response> {
        let url = request.url().clone();
        let bearer = request.headers()["authorization"].to_str().unwrap();
        let next_answer = {
            let mut state = self.state.lock().unwrap();
            if url.path() == "/v1/auth/authenticate" {
                state.exchanges += 1;
                let token = format!("token-{}", state.exchanges);
                let exchange = json!({ "access_token": token, "expires_in": 3600 });
                Some(answer_of(200, exchange.to_string()))
            } else {
                state.reads.push((url.to_string(), bearer.to_owned()));
                state.answers.pop_front()
            }
        };
        match next_answer {
            Some(answer) => Ok(answer.into()),
            None => pending().await,
        }
    }

    fn client(&self, config: Config) -> Client {
        let fake = self.clone();
        let execute = move |_: reqwest::Client, request: reqwest::Request| {
            let answering = fake.clone().answer(request);
            let answer: BoxFuture<_> = Box::pin(answering);
            answer
        };
        let execute: Execute = Arc::new(execute);
        let open_file: OpenFile = Arc::new(|_| unreachable!("a recording reads no file"));
        let dependencies = Dependencies {
            environment: |_: &str| None,
            execute,
            open_web_socket: Arc::new(|_, _| unreachable!("a recording opens no socket")),
            open_file,
            random: Arc::new(|| 0.5),
        };
        Client::with_dependencies(config, dependencies)
    }

    fn recording_of(&self, media_id: &str) -> Recording {
        let api_key = "key".to_owned();
        let config = Config {
            api_key: Some(api_key),
            ..Config::default()
        };
        self.client(config).recording(media_id)
    }

    fn recording(&self) -> Recording {
        self.recording_of("v1.abc")
    }

    fn read_urls(&self) -> Vec<String> {
        let state = self.state.lock().unwrap();
        state.reads.iter().map(|(url, _)| url.clone()).collect()
    }

    fn read_bearers(&self) -> Vec<String> {
        let state = self.state.lock().unwrap();
        state
            .reads
            .iter()
            .map(|(_, bearer)| bearer.clone())
            .collect()
    }
}

const MEDIA_URL: &str = "https://pipeline.eyepop.ai/api/v1/media";

fn answer_of(status: u16, body: impl Into<reqwest::Body>) -> Answer {
    let builder = http::Response::builder().status(status);
    builder.body(body.into()).unwrap()
}

fn range() -> Answer {
    let range = json!({ "start_ns": 0, "end_ns": 5 });
    answer_of(200, range.to_string())
}

fn refusal(status: u16, reason: &str) -> Answer {
    let body = json!({ "error": "media_unavailable", "reason": reason, "message": "in words" });
    answer_of(status, body.to_string())
}

fn clip(video: impl Into<reqwest::Body>, start: &str, end: &str) -> Answer {
    let builder = http::Response::builder()
        .header("X-Start-Ns", start)
        .header("X-End-Ns", end)
        .header("X-Milli-Compute-Units", "1500");
    builder.body(video.into()).unwrap()
}

#[tokio::test]
async fn a_frame_is_one_request_with_the_token_for_its_moment_and_the_whole_pixels_around_its_box()
{
    let jpeg = vec![1, 2];
    let builder = http::Response::builder().header("X-Milli-Compute-Units", "3");
    let answer = builder.body(jpeg.clone().into()).unwrap();
    let eyepop = FakeEyePop::answering([answer]);
    let person: PredictedObject =
        serde_json::from_value(json!({ "x": 20.8, "y": 226.9, "width": 215.7, "height": 631.9 }))
            .unwrap();
    let options = FrameOptions {
        bbox: Some(FrameBox::around(&person).unwrap()),
        max_width: Some(640),
        max_height: Some(480),
    };

    let frame = eyepop
        .recording()
        .frame(1_500_000_000, options)
        .await
        .unwrap();

    let frame_url = format!(
        "{MEDIA_URL}/v1.abc/frame?timestamp=1500000000&bbox=20,226,217,633&maxWidth=640&maxHeight=480"
    );
    assert_eq!(eyepop.read_urls(), [frame_url]);
    assert_eq!(eyepop.read_bearers(), ["Bearer token-1"]);
    assert_eq!(frame.image, jpeg);
    assert_eq!(frame.compute_units, 0.003);
}

#[test]
fn an_object_without_a_size_has_no_box() {
    let point: PredictedObject = serde_json::from_value(json!({ "x": 1, "y": 2 })).unwrap();

    let failure = FrameBox::around(&point).unwrap_err();

    assert_eq!(failure.code, ErrorCode::InvalidRequest);
}

#[tokio::test(start_paused = true)]
async fn a_clip_has_its_real_bounds_and_streams_for_longer_than_a_try_may_take() {
    let (video, arriving) = mpsc::channel::<Bytes>(1);
    let frames = unfold(arriving, |mut arriving| async move {
        let chunk = arriving.recv().await?;
        let frame = Ok::<_, Infallible>(Frame::data(chunk));
        Some((frame, arriving))
    });
    let body = reqwest::Body::wrap(StreamBody::new(Box::pin(frames)).boxed());
    let eyepop = FakeEyePop::answering([clip(body, "90", "210")]);

    let mut recorded = eyepop.recording().clip(100, 200).await.unwrap();
    advance(Duration::from_secs(20 * 60)).await;
    video.send(Bytes::from_static(b"mp4")).await.unwrap();
    drop(video);
    let mut received = Vec::new();
    recorded.video.read_to_end(&mut received).await.unwrap();

    let clip_url = format!("{MEDIA_URL}/v1.abc/clip?start=100&end=200");
    assert_eq!(eyepop.read_urls(), [clip_url]);
    assert_eq!(
        (recorded.start, recorded.end, recorded.compute_units),
        (90, 210, 1.5)
    );
    assert_eq!(received, b"mp4");
}

#[tokio::test]
async fn a_clip_whose_video_breaks_off_fails_the_read_of_it() {
    let first_chunk = Ok(Frame::data(Bytes::from_static(b"mp4")));
    let lost = Err(io::Error::from(io::ErrorKind::ConnectionReset));
    let frames = iter([first_chunk, lost]);
    let body = reqwest::Body::wrap(StreamBody::new(frames));
    let eyepop = FakeEyePop::answering([clip(body, "0", "5")]);

    let mut recorded = eyepop.recording().clip(0, 5).await.unwrap();
    let mut received = Vec::new();
    let outcome = recorded.video.read_to_end(&mut received).await;

    assert!(outcome.is_err(), "{outcome:?}");
}

#[tokio::test]
async fn range_gives_the_moments_eyepop_holds() {
    let eyepop = FakeEyePop::answering([range()]);

    let held = eyepop.recording().range().await.unwrap();

    assert_eq!(held, RecordingRange { start: 0, end: 5 });
}

#[tokio::test]
async fn dataset_status_reads_what_eyepop_sends_for_a_running_recording() {
    let running = json!({
        "mediaId": "v1.abc", "datasetUuid": "uuid", "annotate": true, "popName": "pop",
        "credential": "caller", "startedAt": "2027-01-01T00:00:00Z", "endedAt": null,
        "lastSeenAt": "2027-01-01T00:05:00Z", "coveredNs": null, "lostFlushes": 0,
        "chunks": { "pending": 1, "done": 2, "dropped": 0 }, "drops": { "media_expired": 3 },
        "assets": 2, "bytesUploaded": 9
    });
    let eyepop = FakeEyePop::answering([answer_of(200, running.to_string())]);

    let status = eyepop.recording().dataset_status().await.unwrap();

    assert_eq!(eyepop.read_urls(), [format!("{MEDIA_URL}/v1.abc/dataset")]);
    assert_eq!(
        (
            status.chunks.done,
            status.drops["media_expired"],
            status.ended_at
        ),
        (2, 3, None)
    );
}

#[tokio::test]
async fn a_media_id_is_percent_encoded_into_the_path() {
    let eyepop = FakeEyePop::answering([range()]);

    eyepop.recording_of("a/b?c#d%e").range().await.unwrap();

    let range_url = format!("{MEDIA_URL}/a%2Fb%3Fc%23d%25e/range");
    assert_eq!(eyepop.read_urls(), [range_url]);
}

#[tokio::test]
async fn a_media_id_that_is_a_dot_segment_is_invalid_and_is_not_sent() {
    for media_id in [".", ".."] {
        let eyepop = FakeEyePop::answering([range()]);

        let failure = eyepop.recording_of(media_id).range().await.unwrap_err();

        assert_eq!(failure.code, ErrorCode::InvalidRequest);
        assert_eq!(eyepop.read_urls(), Vec::<String>::new());
    }
}

#[tokio::test]
async fn a_clip_whose_bounds_are_not_numbers_is_unexpected() {
    for (start, end) in [("", "5"), ("0", "later")] {
        let eyepop = FakeEyePop::answering([clip("mp4", start, end)]);

        let failure = eyepop.recording().clip(0, 5).await.err().unwrap();

        assert_eq!(failure.code, ErrorCode::UnexpectedAnswer);
    }
}

#[tokio::test]
async fn the_code_of_a_refusal_is_its_reason_and_the_read_is_not_tried_again() {
    let eyepop = FakeEyePop::answering([refusal(410, "media_expired")]);

    let recording = eyepop.recording();
    let failure = recording
        .frame(0, FrameOptions::default())
        .await
        .unwrap_err();

    assert_eq!(failure.code, ErrorCode::MediaExpired);
    assert_eq!(eyepop.read_urls().len(), 1);
}

#[tokio::test]
async fn a_refused_token_is_renewed_once_and_the_read_sent_again() {
    let answers = [refusal(401, "credential_expired"), range()];
    let eyepop = FakeEyePop::answering(answers);

    eyepop.recording().range().await.unwrap();

    assert_eq!(eyepop.read_bearers(), ["Bearer token-1", "Bearer token-2"]);
}

#[tokio::test(start_paused = true)]
async fn a_read_that_fails_at_eyepop_is_tried_again() {
    let unreachable = refusal(502, "media_cache_unreachable");
    let eyepop = FakeEyePop::answering([unreachable, range()]);

    eyepop.recording().range().await.unwrap();

    assert_eq!(eyepop.read_urls().len(), 2);
}

#[tokio::test(start_paused = true)]
async fn a_moment_that_is_not_recorded_yet_is_tried_again_for_30_seconds() {
    let not_yet = || {
        let mut answer = refusal(425, "media_not_yet_available");
        let ten_seconds = http::HeaderValue::from_static("10");
        answer.headers_mut().insert("retry-after", ten_seconds);
        answer
    };
    let answers = std::iter::repeat_with(not_yet).take(10);
    let eyepop = FakeEyePop::answering(answers);

    let recording = eyepop.recording();
    let failure = recording
        .frame(0, FrameOptions::default())
        .await
        .unwrap_err();

    assert_eq!(failure.code, ErrorCode::MediaNotYetAvailable);
    assert_eq!(eyepop.read_urls().len(), 4);
}

#[tokio::test(start_paused = true)]
async fn a_read_eyepop_does_not_answer_is_timed_out() {
    let eyepop = FakeEyePop::default();

    let failure = eyepop.recording().range().await.unwrap_err();

    assert_eq!(failure.code, ErrorCode::TimedOut);
}

#[tokio::test]
async fn a_missing_api_key_fails_the_read_and_not_recording() {
    let eyepop = FakeEyePop::default();
    let recording = eyepop.client(Config::default()).recording("v1.abc");

    let failure = recording.range().await.unwrap_err();

    assert_eq!(failure.code, ErrorCode::MissingApiKey);
}
