use std::collections::VecDeque;
use std::future::pending;
use std::io;
use std::path::PathBuf;
use std::sync::atomic::{AtomicU32, Ordering};
use std::sync::{Arc, Mutex};
use std::time::Duration;

use base64::Engine;
use base64::engine::general_purpose::URL_SAFE_NO_PAD;
use bytes::Bytes;
use http_body_util::{BodyExt, Full, Limited};
use serde_json::{Value, json};
use tokio::time::sleep;
use tokio::time::{Instant, advance};

use super::{Client, Dependencies};
use crate::http::{BoxFuture, Execute};
use crate::local_file::{ByteStream, OpenFile};
use crate::retry::Random;
use crate::socket_opening::OpenWebSocket;
use crate::{Config, Error, ErrorCode, Photo};

mod lists;
mod network;
mod photos;
mod pipeline;
mod streaming;
mod uploading;

const EXCHANGE_URL: &str = "https://compute.eyepop.ai/v1/auth/authenticate";
const PHOTO_URL: &str = "https://pipeline.eyepop.ai/api/v1/pipeline";

struct SentRequest {
    url: String,
    authorization: String,
    user_agent: Option<String>,
    body: String,
}

const SILENCE: u16 = 0;

#[derive(Default)]
struct FakeState {
    has_varied_jitter: bool,
    answers: VecDeque<(u16, Value)>,
    requests: Vec<SentRequest>,
    opened_files: usize,
}

#[derive(Clone, Default)]
struct FakeEyePop {
    state: Arc<Mutex<FakeState>>,
}

impl FakeEyePop {
    fn answering(answers: impl IntoIterator<Item = (u16, Value)>) -> Self {
        let fake = Self::default();
        let mut state = fake.state.lock().unwrap();
        state.answers.extend(answers);
        drop(state);
        fake
    }

    async fn answer(self, mut request: reqwest::Request) -> reqwest::Result<reqwest::Response> {
        tokio::task::yield_now().await;
        let url = request.url().to_string();
        let authorization_header = request.headers()["authorization"].to_str();
        let authorization = authorization_header.unwrap().to_owned();
        let user_agent_header = request.headers().get("user-agent");
        let as_text = |header: &http::HeaderValue| header.to_str().unwrap().to_owned();
        let user_agent = user_agent_header.map(as_text);
        let body_bytes = match request.body_mut().take() {
            Some(body) => body.collect().await.unwrap().to_bytes(),
            None => Default::default(),
        };
        let body = String::from_utf8_lossy(&body_bytes).into_owned();
        let sent_request = SentRequest {
            url,
            authorization,
            user_agent,
            body,
        };
        let (status, answer) = self.next_answer_to(sent_request);
        if status == SILENCE {
            pending::<()>().await;
        }
        let answer_body = body_of_answer(&answer);
        let mut response_builder = http::Response::builder().status(status);
        if let Some(seconds) = answer["retry_after"].as_u64() {
            response_builder = response_builder.header("retry-after", seconds);
        }
        let response = response_builder.body(answer_body).unwrap();
        let received = response.into();
        Ok(received)
    }

    fn next_answer_to(&self, sent_request: SentRequest) -> (u16, Value) {
        let mut state = self.state.lock().unwrap();
        state.requests.push(sent_request);
        let next_answer = state.answers.pop_front();
        next_answer.expect("no answer left")
    }

    fn client(&self, config: Config) -> Client {
        let no_pipeline: OpenWebSocket = Arc::new(|_, _| unreachable!("no socket in this test"));
        self.client_with(config, no_pipeline)
    }

    fn with_varied_jitter(self) -> Self {
        self.state.lock().unwrap().has_varied_jitter = true;
        self
    }

    fn client_with(&self, config: Config, open_web_socket: OpenWebSocket) -> Client {
        let fake = self.clone();
        let execute = move |_: reqwest::Client, request: reqwest::Request| {
            let answering = fake.clone().answer(request);
            let answer: BoxFuture<_> = Box::pin(answering);
            answer
        };
        let execute: Execute = Arc::new(execute);
        let opening = self.clone();
        let open_file: OpenFile = Arc::new(move |path| {
            opening.state.lock().unwrap().opened_files += 1;
            open_fake_file(path)
        });
        let random: Random = if self.state.lock().unwrap().has_varied_jitter {
            // The golden ratio spreads the draws evenly, so no two photos keep in step.
            let draws = AtomicU32::new(1);
            Arc::new(move || (f64::from(draws.fetch_add(1, Ordering::SeqCst)) * 0.618_034).fract())
        } else {
            Arc::new(|| 0.5)
        };
        let dependencies = Dependencies {
            environment: |_: &str| None,
            execute,
            open_web_socket,
            open_file,
            random,
        };
        Client::with_dependencies(config, dependencies)
    }

    fn opened_files(&self) -> usize {
        self.state.lock().unwrap().opened_files
    }

    fn sent_urls(&self) -> Vec<String> {
        let state = self.state.lock().unwrap();
        state.requests.iter().map(url_of).collect()
    }

    fn authorization_of(&self, request_index: usize) -> String {
        let state = self.state.lock().unwrap();
        state.requests[request_index].authorization.clone()
    }

    fn photo_authorizations(&self) -> Vec<String> {
        let state = self.state.lock().unwrap();
        let is_photo = |request: &&SentRequest| request.url == PHOTO_URL;
        let authorization_of = |request: &SentRequest| request.authorization.clone();
        let photos = state.requests.iter().filter(is_photo);
        photos.map(authorization_of).collect()
    }

    fn sent_user_agents(&self) -> Vec<Option<String>> {
        let state = self.state.lock().unwrap();
        let user_agent_of = |request: &SentRequest| request.user_agent.clone();
        state.requests.iter().map(user_agent_of).collect()
    }

    fn body_of(&self, request_index: usize) -> String {
        let state = self.state.lock().unwrap();
        state.requests[request_index].body.clone()
    }
}

fn body_of_answer(answer: &Value) -> reqwest::Body {
    if !answer.is_null() {
        let answer_text = answer.to_string();
        return answer_text.into();
    }
    let unread_bytes = Bytes::from_static(b"unread");
    let full_body = Full::new(unread_bytes);
    let breaking_body = Limited::new(full_body, 0);
    reqwest::Body::wrap(breaking_body)
}

fn url_of(request: &SentRequest) -> String {
    request.url.clone()
}

const VIDEO_FILE_BYTES: &[u8] = b"0123456789";

fn open_fake_file(path: PathBuf) -> BoxFuture<io::Result<ByteStream>> {
    let found = match path.to_str() {
        Some("photos/dog.jpg") => Ok(b"dog".as_slice()),
        Some("/videos/clip.mov" | "clip.mp4") => Ok(VIDEO_FILE_BYTES),
        _ => Err(io::Error::from(io::ErrorKind::NotFound)),
    };
    let stream = found.map(|bytes| {
        let stream: ByteStream = Box::pin(bytes);
        stream
    });
    let is_slow = path.ends_with("slow.jpg");
    let opening = async move {
        if is_slow {
            sleep(Duration::from_secs(5)).await;
            let dog: ByteStream = Box::pin(b"dog".as_slice());
            return Ok(dog);
        }
        stream
    };
    Box::pin(opening)
}

fn with_key() -> Config {
    let api_key = "key".to_owned();
    Config {
        api_key: Some(api_key),
        ..Config::default()
    }
}

fn exchanged() -> (u16, Value) {
    exchanged_for("token")
}

fn exchanged_for(token: &str) -> (u16, Value) {
    let answer = json!({ "access_token": token, "expires_in": 3600 });
    (200, answer)
}

fn found_nothing() -> (u16, Value) {
    (200, json!({ "predictions": [] }))
}

fn expired() -> (u16, Value) {
    (401, json!({ "error": "credential_expired" }))
}

fn refused_with_a_lost_body() -> (u16, Value) {
    (403, Value::Null)
}

fn overloaded_asking_to_wait(seconds: u64) -> (u16, Value) {
    (
        503,
        json!({ "error": "overloaded", "retry_after": seconds }),
    )
}

fn no_answer() -> (u16, Value) {
    (SILENCE, Value::Null)
}

fn with_key_and_timeout(seconds: u64) -> Config {
    let timeout = Duration::from_secs(seconds);
    Config {
        timeout: Some(timeout),
        ..with_key()
    }
}

fn signed_in() -> FakeEyePop {
    let answers = [exchanged(), found_nothing()];
    FakeEyePop::answering(answers)
}

async fn run_on(client: &Client, photo: Photo) -> Result<crate::Result, Error> {
    client.run("eyepop.person", photo).await
}

async fn run_cat(client: &Client) -> Result<crate::Result, Error> {
    let cat_bytes = b"cat".to_vec();
    let photo = Photo::bytes(cat_bytes);
    run_on(client, photo).await
}

async fn run_cat_with(eyepop: &FakeEyePop, config: Config) -> Result<crate::Result, Error> {
    let client = eyepop.client(config);
    run_cat(&client).await
}

#[tokio::test]
async fn the_exchange_sends_the_api_key() {
    let eyepop = signed_in();
    let config = with_key();

    run_cat_with(&eyepop, config).await.unwrap();

    let authorization = eyepop.authorization_of(0);
    assert_eq!(authorization, "Bearer key");
}

#[tokio::test]
async fn every_request_names_the_user_agent_of_the_config() {
    let eyepop = signed_in();
    let app_name = "my-app/1.0".to_owned();
    let config = Config {
        user_agent: Some(app_name.clone()),
        ..with_key()
    };

    run_cat_with(&eyepop, config).await.unwrap();

    let user_agents = eyepop.sent_user_agents();
    let named = Some(app_name);
    assert_eq!(user_agents, [named.clone(), named]);
}

#[tokio::test]
async fn a_photo_goes_to_the_pipeline_with_the_exchanged_token() {
    let eyepop = signed_in();
    let config = with_key();

    run_cat_with(&eyepop, config).await.unwrap();

    let urls = eyepop.sent_urls();
    let authorization = eyepop.authorization_of(1);
    assert_eq!(urls[1], PHOTO_URL);
    assert_eq!(authorization, "Bearer token");
}

#[tokio::test]
async fn the_request_part_carries_the_pop_of_the_ability() {
    let eyepop = signed_in();
    let config = with_key();

    run_cat_with(&eyepop, config).await.unwrap();

    let form = eyepop.body_of(1);
    let request_part = "name=\"request\"\r\nContent-Type: application/json\r\n\r\n{\"pop\":{\"components\":[{\"ability\":\"eyepop.person:latest\",\"type\":\"inference\"}]}}\r\n";
    let carries_the_pop = form.contains(request_part);
    assert!(carries_the_pop, "{form}");
}

#[tokio::test]
async fn the_image_part_is_labelled_as_an_image() {
    let eyepop = signed_in();
    let config = with_key();

    run_cat_with(&eyepop, config).await.unwrap();

    let form = eyepop.body_of(1);
    let image_part_headers = "name=\"image\"; filename=\"image\"\r\nContent-Type: image/*\r\n";
    let is_labelled_as_an_image = form.contains(image_part_headers);
    assert!(is_labelled_as_an_image, "{form}");
}

#[tokio::test]
async fn a_pop_given_as_json_is_sent_as_it_is() {
    let eyepop = signed_in();
    let config = with_key();
    let client = eyepop.client(config);
    let pop = json!({ "components": [{ "type": "newStep", "newSetting": 1 }] });
    let cat_bytes = b"cat".to_vec();

    client.run(pop, cat_bytes).await.unwrap();

    let form = eyepop.body_of(1);
    let unchanged_pop = r#"{"pop":{"components":[{"newSetting":1,"type":"newStep"}]}}"#;
    let carries_the_pop = form.contains(unchanged_pop);
    assert!(carries_the_pop, "{form}");
}

#[tokio::test]
async fn a_result_carries_its_predictions_as_eyepop_sent_them() {
    let frame = json!({
        "embeddings": [{ "x": 0.5 }],
        "objects": [{ "classLabel": "person", "newMember": "kept" }]
    });
    let answer = json!({ "predictions": [frame.clone()] });
    let answers = [exchanged(), (200, answer)];
    let eyepop = FakeEyePop::answering(answers);
    let config = with_key();

    let result = run_cat_with(&eyepop, config).await.unwrap();

    assert_eq!(result.predictions_json, [frame]);
}

#[tokio::test]
async fn a_prediction_that_cannot_be_read_fails_the_run() {
    let unreadable = json!({ "predictions": [{ "objects": "none" }] });
    let answers = [exchanged(), (200, unreadable)];
    let eyepop = FakeEyePop::answering(answers);
    let config = with_key();

    let failure = run_cat_with(&eyepop, config).await.unwrap_err();

    assert_eq!(failure.code, ErrorCode::UnexpectedAnswer);
}

#[tokio::test]
async fn an_empty_frame_lists_no_objects() {
    let frame = json!({ "predictions": [{ "source_width": 4, "source_height": 3 }] });
    let answers = [exchanged(), (200, frame)];
    let eyepop = FakeEyePop::answering(answers);
    let config = with_key();

    let result = run_cat_with(&eyepop, config).await.unwrap();

    let objects = result.predictions[0].objects.as_deref();
    let object_count = objects.map(<[_]>::len);
    let no_objects = Some(0);
    assert_eq!(object_count, no_objects);
}

#[tokio::test]
async fn compute_units_are_counted_in_whole_units() {
    let answer = json!({ "predictions": [], "milliComputeUnits": 1500 });
    let answers = [exchanged(), (200, answer)];
    let eyepop = FakeEyePop::answering(answers);
    let config = with_key();

    let result = run_cat_with(&eyepop, config).await.unwrap();

    assert_eq!(result.compute_units, 1.5);
}

#[tokio::test]
async fn clones_running_at_once_share_one_exchange() {
    let answers = [exchanged(), found_nothing(), found_nothing()];
    let eyepop = FakeEyePop::answering(answers);
    let config = with_key();
    let client = eyepop.client(config);
    let clone = client.clone();

    let first = run_cat(&client);
    let second = run_cat(&clone);
    let (first, second) = tokio::join!(first, second);

    first.unwrap();
    second.unwrap();
    let urls = eyepop.sent_urls();
    assert_eq!(urls, [EXCHANGE_URL, PHOTO_URL, PHOTO_URL]);
}

#[tokio::test]
async fn a_failed_exchange_is_tried_again_by_the_next_run() {
    let refused = (401, json!({}));
    let answers = [refused, exchanged(), found_nothing()];
    let eyepop = FakeEyePop::answering(answers);
    let config = with_key();
    let client = eyepop.client(config);

    let first = run_cat(&client).await;
    let second = run_cat(&client).await;

    let first_failed = first.is_err();
    let second_succeeded = second.is_ok();
    assert!(first_failed);
    assert!(second_succeeded, "{second:?}");
}

#[tokio::test(start_paused = true)]
async fn a_token_is_renewed_60_seconds_before_it_expires() {
    let answers = [
        exchanged_for("first"),
        found_nothing(),
        found_nothing(),
        exchanged_for("second"),
        found_nothing(),
    ];
    let eyepop = FakeEyePop::answering(answers);
    let config = with_key();
    let client = eyepop.client(config);

    run_cat(&client).await.unwrap();
    advance(Duration::from_secs(3539)).await;
    run_cat(&client).await.unwrap();
    advance(Duration::from_secs(1)).await;
    run_cat(&client).await.unwrap();

    let authorizations = eyepop.photo_authorizations();
    assert_eq!(
        authorizations,
        ["Bearer first", "Bearer first", "Bearer second"]
    );
}

#[tokio::test]
async fn a_token_that_never_expires_is_an_unexpected_answer() {
    let endless = json!({ "access_token": "token", "expires_in": u64::MAX });
    let eyepop = FakeEyePop::answering([(200, endless)]);
    let config = with_key();

    let failure = run_cat_with(&eyepop, config).await.unwrap_err();

    assert_eq!(failure.code, ErrorCode::UnexpectedAnswer);
}

#[tokio::test]
async fn a_refused_token_is_renewed_once_and_the_photo_sent_again() {
    let answers = [
        exchanged_for("first"),
        expired(),
        exchanged_for("second"),
        found_nothing(),
    ];
    let eyepop = FakeEyePop::answering(answers);
    let config = with_key();

    run_cat_with(&eyepop, config).await.unwrap();

    let authorizations = eyepop.photo_authorizations();
    assert_eq!(authorizations, ["Bearer first", "Bearer second"]);
}

#[tokio::test]
async fn a_refused_token_that_the_exchange_gives_again_is_not_sent_again() {
    let answers = [exchanged_for("same"), expired(), exchanged_for("same")];
    let eyepop = FakeEyePop::answering(answers);
    let config = with_key();

    let failure = run_cat_with(&eyepop, config).await.unwrap_err();

    assert_eq!(failure.code, ErrorCode::Unauthorized);
    let authorizations = eyepop.photo_authorizations();
    assert_eq!(authorizations, ["Bearer same"]);
}

#[tokio::test]
async fn a_renewed_token_that_is_refused_too_is_not_sent_by_the_next_run() {
    let answers = [
        exchanged_for("first"),
        expired(),
        exchanged_for("second"),
        expired(),
        exchanged_for("third"),
        found_nothing(),
    ];
    let eyepop = FakeEyePop::answering(answers);
    let config = with_key();
    let client = eyepop.client(config);

    let first_run = run_cat(&client).await;
    run_cat(&client).await.unwrap();

    assert!(first_run.is_err(), "{first_run:?}");
    let authorizations = eyepop.photo_authorizations();
    assert_eq!(
        authorizations,
        ["Bearer first", "Bearer second", "Bearer third"]
    );
}

#[tokio::test]
async fn a_refused_request_fails_the_run_with_its_code() {
    let refused = (403, json!({}));
    let eyepop = FakeEyePop::answering([refused]);
    let config = with_key();

    let failure = run_cat_with(&eyepop, config).await.unwrap_err();

    assert_eq!(failure.code, ErrorCode::Forbidden);
}

#[tokio::test]
async fn a_refusal_with_a_lost_body_keeps_the_code_of_its_status() {
    let answers = [refused_with_a_lost_body()];
    let eyepop = FakeEyePop::answering(answers);
    let config = with_key();

    let failure = run_cat_with(&eyepop, config).await.unwrap_err();

    assert_eq!(failure.code, ErrorCode::Forbidden);
}

#[tokio::test]
async fn a_refusal_with_a_lost_body_has_the_loss_as_its_source() {
    let answers = [refused_with_a_lost_body()];
    let eyepop = FakeEyePop::answering(answers);
    let config = with_key();

    let failure = run_cat_with(&eyepop, config).await.unwrap_err();

    let source = std::error::Error::source(&failure);
    let has_a_source = source.is_some();
    assert!(has_a_source);
}

#[tokio::test]
async fn a_jwt_naming_an_account_is_sent_as_it_is() {
    let claims = json!({ "https://ident.eyepop.ai/account-uuid": "account" });
    let claims_text = claims.to_string();
    let payload = URL_SAFE_NO_PAD.encode(claims_text);
    let jwt = format!("header.{payload}.signature");
    let expected_authorization = format!("Bearer {jwt}");
    let answers = [found_nothing()];
    let eyepop = FakeEyePop::answering(answers);
    let config = Config {
        jwt: Some(jwt),
        ..Config::default()
    };

    let outcome = run_cat_with(&eyepop, config).await;

    let authorization = eyepop.authorization_of(0);
    assert_eq!(authorization, expected_authorization);
    let succeeded = outcome.is_ok();
    assert!(succeeded, "{outcome:?}");
}

#[tokio::test]
async fn the_exchange_names_the_account() {
    let eyepop = signed_in();
    let account_uuid = "account".to_owned();
    let config = Config {
        account_uuid: Some(account_uuid),
        ..with_key()
    };

    run_cat_with(&eyepop, config).await.unwrap();

    let urls = eyepop.sent_urls();
    let exchange_url = format!("{EXCHANGE_URL}?account_uuid=account");
    assert_eq!(urls[0], exchange_url);
}

#[tokio::test]
async fn a_missing_key_fails_the_run() {
    let eyepop = FakeEyePop::default();
    let config = Config::default();

    let failure = run_cat_with(&eyepop, config).await.unwrap_err();

    assert_eq!(failure.code, ErrorCode::MissingApiKey);
}

#[tokio::test]
async fn a_url_that_is_not_a_web_address_fails_the_run() {
    let eyepop = FakeEyePop::default();
    let pipeline_url = "localhost:8080".to_owned();
    let config = Config {
        pipeline_url: Some(pipeline_url),
        ..with_key()
    };

    let failure = run_cat_with(&eyepop, config).await.unwrap_err();

    assert_eq!(failure.code, ErrorCode::InvalidRequest);
}

#[tokio::test]
async fn a_rejected_url_is_not_repeated_in_the_error() {
    let eyepop = FakeEyePop::default();
    let pipeline_url = "ftp://user:hunter2@example.com".to_owned();
    let config = Config {
        pipeline_url: Some(pipeline_url),
        ..with_key()
    };

    let failure = run_cat_with(&eyepop, config).await.unwrap_err();
    let shown = failure.to_string();

    assert!(!shown.contains("hunter2"));
}

#[tokio::test]
async fn a_photo_file_is_read_by_its_path_without_the_file_scheme() {
    let eyepop = signed_in();
    let config = with_key();
    let client = eyepop.client(config);
    let photo = Photo::file("file://photos/dog.jpg");

    run_on(&client, photo).await.unwrap();

    let form = eyepop.body_of(1);
    let carries_the_dog = form.contains("\r\n\r\ndog\r\n");
    assert!(carries_the_dog, "{form}");
}

#[tokio::test]
async fn a_file_that_cannot_be_read_is_file_unreadable() {
    let eyepop = FakeEyePop::default();
    let config = with_key();
    let client = eyepop.client(config);
    let photo = Photo::file("missing.jpg");

    let failure = run_on(&client, photo).await.unwrap_err();

    assert_eq!(failure.code, ErrorCode::FileUnreadable);
}

#[tokio::test]
async fn an_unreadable_file_is_the_source_of_the_error() {
    let eyepop = FakeEyePop::default();
    let config = with_key();
    let client = eyepop.client(config);
    let photo = Photo::file("missing.jpg");

    let failure = run_on(&client, photo).await.unwrap_err();

    let source = std::error::Error::source(&failure);
    let has_a_source = source.is_some();
    assert!(has_a_source);
}

#[tokio::test(start_paused = true)]
async fn a_temporary_failure_is_retried_no_sooner_than_retry_after() {
    let answers = [exchanged(), overloaded_asking_to_wait(20), found_nothing()];
    let eyepop = FakeEyePop::answering(answers);
    let config = with_key();
    let started_at = Instant::now();

    run_cat_with(&eyepop, config).await.unwrap();

    let waited = started_at.elapsed();
    assert!(waited >= Duration::from_secs(20), "{waited:?}");
}

#[tokio::test(start_paused = true)]
async fn a_failed_exchange_is_retried_within_the_run() {
    let answers = [overloaded_asking_to_wait(1), exchanged(), found_nothing()];
    let eyepop = FakeEyePop::answering(answers);
    let config = with_key();

    run_cat_with(&eyepop, config).await.unwrap();

    let urls = eyepop.sent_urls();
    assert_eq!(urls, [EXCHANGE_URL, EXCHANGE_URL, PHOTO_URL]);
}

#[tokio::test(start_paused = true)]
async fn a_refusal_of_the_request_is_not_retried() {
    let invalid_pop = (400, json!({ "error": "invalid_pop" }));
    let eyepop = FakeEyePop::answering([exchanged(), invalid_pop]);
    let config = with_key();

    let failure = run_cat_with(&eyepop, config).await.unwrap_err();

    assert_eq!(failure.code, ErrorCode::InvalidPop);
}

#[tokio::test(start_paused = true)]
async fn the_last_error_is_given_when_the_next_wait_would_pass_the_deadline() {
    let answers = [exchanged(), overloaded_asking_to_wait(11)];
    let eyepop = FakeEyePop::answering(answers);
    let config = with_key_and_timeout(10);

    let failure = run_cat_with(&eyepop, config).await.unwrap_err();

    assert_eq!(failure.code, ErrorCode::Overloaded);
}

#[tokio::test(start_paused = true)]
async fn a_try_without_an_answer_times_out() {
    let eyepop = FakeEyePop::answering([exchanged(), no_answer()]);
    let config = with_key_and_timeout(10);

    let failure = run_cat_with(&eyepop, config).await.unwrap_err();

    assert_eq!(failure.code, ErrorCode::TimedOut);
}

#[tokio::test(start_paused = true)]
async fn a_try_is_given_up_after_3_minutes_and_made_again() {
    let answers = [exchanged(), no_answer(), found_nothing()];
    let eyepop = FakeEyePop::answering(answers);
    let config = with_key();
    let started_at = Instant::now();

    run_cat_with(&eyepop, config).await.unwrap();

    let waited = started_at.elapsed();
    let one_try_and_a_short_wait = Duration::from_secs(180)..Duration::from_secs(182);
    assert!(one_try_and_a_short_wait.contains(&waited), "{waited:?}");
}

#[tokio::test(start_paused = true)]
async fn a_user_agent_that_cannot_be_sent_is_an_invalid_request() {
    let eyepop = FakeEyePop::default();
    let app_name = "my\napp".to_owned();
    let config = Config {
        user_agent: Some(app_name),
        ..with_key()
    };

    let failure = run_cat_with(&eyepop, config).await.unwrap_err();

    assert_eq!(failure.code, ErrorCode::InvalidRequest);
}
