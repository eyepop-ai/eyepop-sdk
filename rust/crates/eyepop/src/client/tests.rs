use std::collections::VecDeque;
use std::io;
use std::path::PathBuf;
use std::sync::{Arc, Mutex};

use base64::Engine;
use base64::engine::general_purpose::URL_SAFE_NO_PAD;
use http_body_util::BodyExt;
use serde_json::{Value, json};

use super::{Client, Dependencies};
use crate::http::{BoxFuture, Execute};
use crate::local_file::ReadFile;
use crate::{Config, Error, ErrorCode, Photo};

const EXCHANGE_URL: &str = "https://compute.eyepop.ai/v1/auth/authenticate";
const PHOTO_URL: &str = "https://pipeline.eyepop.ai/api/v1/pipeline";

struct SentRequest {
    url: String,
    authorization: String,
    body: String,
}

#[derive(Clone, Default)]
struct FakeEyePop {
    answers: Arc<Mutex<VecDeque<(u16, Value)>>>,
    requests: Arc<Mutex<Vec<SentRequest>>>,
}

impl FakeEyePop {
    fn answering(answers: impl IntoIterator<Item = (u16, Value)>) -> Self {
        let fake = Self::default();
        let mut queued_answers = fake.answers.lock().unwrap();
        queued_answers.extend(answers);
        drop(queued_answers);
        fake
    }

    async fn answer(self, mut request: reqwest::Request) -> reqwest::Result<reqwest::Response> {
        tokio::task::yield_now().await;
        let url = request.url().to_string();
        let authorization_header = request.headers()["authorization"].to_str();
        let authorization = authorization_header.unwrap().to_owned();
        let body_bytes = match request.body_mut().take() {
            Some(body) => body.collect().await.unwrap().to_bytes(),
            None => Default::default(),
        };
        let body = String::from_utf8_lossy(&body_bytes).into_owned();
        let sent_request = SentRequest {
            url,
            authorization,
            body,
        };
        self.requests.lock().unwrap().push(sent_request);
        let next_answer = self.answers.lock().unwrap().pop_front();
        let (status, answer) = next_answer.expect("no answer left");
        let answer_text = answer.to_string();
        let response_builder = http::Response::builder().status(status);
        let response = response_builder.body(answer_text).unwrap();
        let received = response.into();
        Ok(received)
    }

    fn client(&self, config: Config) -> Client {
        let fake = self.clone();
        let execute = move |_: reqwest::Client, request: reqwest::Request| {
            let answering = fake.clone().answer(request);
            let answer: BoxFuture<_> = Box::pin(answering);
            answer
        };
        let execute: Execute = Arc::new(execute);
        let read_file: ReadFile = Arc::new(read_fake_file);
        let dependencies = Dependencies {
            environment: |_: &str| None,
            execute,
            read_file,
        };
        Client::with_dependencies(config, dependencies)
    }

    fn sent_urls(&self) -> Vec<String> {
        let requests = self.requests.lock().unwrap();
        requests.iter().map(url_of).collect()
    }

    fn authorization_of(&self, request_index: usize) -> String {
        let requests = self.requests.lock().unwrap();
        requests[request_index].authorization.clone()
    }

    fn body_of(&self, request_index: usize) -> String {
        let requests = self.requests.lock().unwrap();
        requests[request_index].body.clone()
    }
}

fn url_of(request: &SentRequest) -> String {
    request.url.clone()
}

fn read_fake_file(path: PathBuf) -> BoxFuture<io::Result<Vec<u8>>> {
    let is_the_dog = path.to_str() == Some("photos/dog.jpg");
    let found = if is_the_dog {
        let dog_bytes = b"dog".to_vec();
        Ok(dog_bytes)
    } else {
        let not_found = io::Error::from(io::ErrorKind::NotFound);
        Err(not_found)
    };
    let reading = async move { found };
    Box::pin(reading)
}

fn with_key() -> Config {
    let api_key = "key".to_owned();
    Config {
        api_key: Some(api_key),
        ..Config::default()
    }
}

fn exchanged() -> (u16, Value) {
    (200, json!({ "access_token": "token" }))
}

fn found_nothing() -> (u16, Value) {
    (200, json!({ "predictions": [] }))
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
    assert!(form.contains(request_part), "{form}");
}

#[tokio::test]
async fn the_image_part_is_labelled_as_an_image() {
    let eyepop = signed_in();
    let config = with_key();

    run_cat_with(&eyepop, config).await.unwrap();

    let form = eyepop.body_of(1);
    let image_part_headers = "name=\"image\"; filename=\"image\"\r\nContent-Type: image/*\r\n";
    assert!(form.contains(image_part_headers), "{form}");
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
    assert_eq!(object_count, Some(0));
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

    assert!(first.is_err());
    assert!(second.is_ok(), "{second:?}");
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
async fn a_jwt_naming_an_account_is_sent_as_it_is() {
    let claims = json!({ "https://ident.eyepop.ai/account-uuid": "account" });
    let claims_text = claims.to_string();
    let payload = URL_SAFE_NO_PAD.encode(claims_text);
    let jwt = format!("header.{payload}.signature");
    let expected_authorization = format!("Bearer {jwt}");
    let eyepop = FakeEyePop::answering([found_nothing()]);
    let config = Config {
        jwt: Some(jwt),
        ..Config::default()
    };

    let outcome = run_cat_with(&eyepop, config).await;

    let authorization = eyepop.authorization_of(0);
    assert_eq!(authorization, expected_authorization);
    assert!(outcome.is_ok(), "{outcome:?}");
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
async fn a_photo_file_is_read_by_its_path_without_the_file_scheme() {
    let eyepop = signed_in();
    let config = with_key();
    let client = eyepop.client(config);
    let photo = Photo::file("file://photos/dog.jpg");

    run_on(&client, photo).await.unwrap();

    let form = eyepop.body_of(1);
    assert!(form.contains("\r\n\r\ndog\r\n"), "{form}");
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
    assert!(source.is_some());
}
