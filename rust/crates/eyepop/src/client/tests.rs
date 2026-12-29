use std::collections::VecDeque;
use std::io;
use std::sync::{Arc, Mutex};

use base64::Engine;
use base64::engine::general_purpose::URL_SAFE_NO_PAD;
use http_body_util::BodyExt;
use serde_json::{Value, json};

use super::{Client, Dependencies};
use crate::http::Execute;
use crate::local_file::ReadFile;
use crate::{Config, ErrorCode, Photo};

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
        fake.answers.lock().unwrap().extend(answers);
        fake
    }

    fn execute(&self) -> Execute {
        let fake = self.clone();
        Arc::new(move |_, mut request| {
            let fake = fake.clone();
            Box::pin(async move {
                tokio::task::yield_now().await;
                let url = request.url().to_string();
                let authorization = request.headers()["authorization"].to_str().unwrap();
                let authorization = authorization.to_owned();
                let body = match request.body_mut().take() {
                    Some(body) => body.collect().await.unwrap().to_bytes(),
                    None => Default::default(),
                };
                let body = String::from_utf8_lossy(&body).into_owned();
                fake.requests.lock().unwrap().push(SentRequest {
                    url,
                    authorization,
                    body,
                });
                let next_answer = fake.answers.lock().unwrap().pop_front();
                let (status, answer) = next_answer.expect("no answer left");
                let response = http::Response::builder().status(status);
                Ok(response.body(answer.to_string()).unwrap().into())
            })
        })
    }

    fn client(&self, config: Config) -> Client {
        let read_file: ReadFile = Arc::new(|path| {
            Box::pin(async move {
                match path.to_str() {
                    Some("photos/dog.jpg") => Ok(b"dog".to_vec()),
                    _ => Err(io::Error::from(io::ErrorKind::NotFound)),
                }
            })
        });
        let dependencies = Dependencies {
            environment: |_: &str| None,
            execute: self.execute(),
            read_file,
        };
        Client::with_dependencies(config, dependencies)
    }

    fn sent_urls(&self) -> Vec<String> {
        let requests = self.requests.lock().unwrap();
        requests.iter().map(|request| request.url.clone()).collect()
    }
}

fn with_key() -> Config {
    Config {
        api_key: Some("key".to_owned()),
        ..Config::default()
    }
}

fn exchanged() -> (u16, Value) {
    (200, json!({ "access_token": "token" }))
}

fn found_nothing() -> (u16, Value) {
    (200, json!({ "predictions": [] }))
}

const EXCHANGE_URL: &str = "https://compute.eyepop.ai/v1/auth/authenticate";
const PHOTO_URL: &str = "https://pipeline.eyepop.ai/api/v1/pipeline";

#[tokio::test]
async fn a_photo_is_one_multipart_request_with_the_exchanged_token() {
    let eyepop = FakeEyePop::answering([exchanged(), found_nothing()]);
    let client = eyepop.client(with_key());

    client.run("eyepop.person", b"cat".to_vec()).await.unwrap();

    assert_eq!(eyepop.sent_urls(), [EXCHANGE_URL, PHOTO_URL]);
    let requests = eyepop.requests.lock().unwrap();
    assert_eq!(requests[0].authorization, "Bearer key");
    assert_eq!(requests[1].authorization, "Bearer token");
    let form = &requests[1].body;
    assert!(form.contains("name=\"request\"\r\nContent-Type: application/json\r\n\r\n{\"pop\":{\"components\":[{\"ability\":\"eyepop.person:latest\",\"type\":\"inference\"}]}}\r\n"), "{form}");
    assert!(
        form.contains("name=\"image\"; filename=\"image\"\r\nContent-Type: image/*\r\n\r\ncat\r\n"),
        "{form}"
    );
}

#[tokio::test]
async fn an_answer_lists_objects_and_counts_whole_compute_units() {
    let answer = json!({ "predictions": [{ "source_width": 4, "source_height": 3 }], "milliComputeUnits": 1500 });
    let eyepop = FakeEyePop::answering([exchanged(), (200, answer)]);
    let client = eyepop.client(with_key());

    let result = client.run("eyepop.person", b"cat".to_vec()).await.unwrap();

    assert!(result.predictions[0].objects.as_ref().unwrap().is_empty());
    assert_eq!(result.compute_units, 1.5);
}

#[tokio::test]
async fn clones_running_at_once_share_one_exchange() {
    let eyepop = FakeEyePop::answering([exchanged(), found_nothing(), found_nothing()]);
    let client = eyepop.client(with_key());
    let clone = client.clone();

    let first = client.run("eyepop.person", b"cat".to_vec());
    let second = clone.run("eyepop.person", b"dog".to_vec());
    let (first, second) = tokio::join!(first.into_future(), second.into_future());

    first.unwrap();
    second.unwrap();
    assert_eq!(eyepop.sent_urls(), [EXCHANGE_URL, PHOTO_URL, PHOTO_URL]);
}

#[tokio::test]
async fn a_failed_exchange_is_tried_again_by_the_next_run() {
    let refused = (401, json!({}));
    let eyepop = FakeEyePop::answering([refused, exchanged(), found_nothing()]);
    let client = eyepop.client(with_key());

    let failure = client.run("eyepop.person", b"cat".to_vec()).await;
    let success = client.run("eyepop.person", b"cat".to_vec()).await;

    assert_eq!(failure.unwrap_err().code, ErrorCode::Unauthorized);
    success.unwrap();
}

#[tokio::test]
async fn a_jwt_naming_an_account_is_sent_as_it_is() {
    let claims = json!({ "https://ident.eyepop.ai/account-uuid": "account" });
    let payload = URL_SAFE_NO_PAD.encode(claims.to_string());
    let jwt = format!("header.{payload}.signature");
    let eyepop = FakeEyePop::answering([found_nothing()]);
    let client = eyepop.client(Config {
        jwt: Some(jwt.clone()),
        ..Config::default()
    });

    client.run("eyepop.person", b"cat".to_vec()).await.unwrap();

    let requests = eyepop.requests.lock().unwrap();
    assert_eq!(requests[0].url, PHOTO_URL);
    assert_eq!(requests[0].authorization, format!("Bearer {jwt}"));
}

#[tokio::test]
async fn the_exchange_names_the_account() {
    let eyepop = FakeEyePop::answering([exchanged(), found_nothing()]);
    let client = eyepop.client(Config {
        account_uuid: Some("account".to_owned()),
        ..with_key()
    });

    client.run("eyepop.person", b"cat".to_vec()).await.unwrap();

    let exchange_url = format!("{EXCHANGE_URL}?account_uuid=account");
    assert_eq!(eyepop.sent_urls()[0], exchange_url);
}

#[tokio::test]
async fn a_missing_key_fails_the_run_before_any_request() {
    let eyepop = FakeEyePop::default();
    let client = eyepop.client(Config::default());

    let failure = client.run("eyepop.person", b"cat".to_vec()).await;

    assert_eq!(failure.unwrap_err().code, ErrorCode::MissingApiKey);
    assert!(eyepop.sent_urls().is_empty());
}

#[tokio::test]
async fn a_url_that_is_not_a_web_address_fails_the_run() {
    let client = FakeEyePop::default().client(Config {
        pipeline_url: Some("localhost:8080".to_owned()),
        ..with_key()
    });

    let failure = client.run("eyepop.person", b"cat".to_vec()).await;

    assert_eq!(failure.unwrap_err().code, ErrorCode::InvalidRequest);
}

#[tokio::test]
async fn a_photo_file_is_read_by_its_path_without_the_file_scheme() {
    let eyepop = FakeEyePop::answering([exchanged(), found_nothing()]);
    let client = eyepop.client(with_key());
    let photo = Photo::file("file://photos/dog.jpg");

    client.run("eyepop.person", photo).await.unwrap();

    let requests = eyepop.requests.lock().unwrap();
    assert!(requests[1].body.contains("\r\n\r\ndog\r\n"));
}

#[tokio::test]
async fn a_file_that_cannot_be_read_fails_the_run_with_its_cause() {
    let client = FakeEyePop::default().client(with_key());

    let failure = client
        .run("eyepop.person", Photo::file("missing.jpg"))
        .await;

    let failure = failure.unwrap_err();
    assert_eq!(failure.code, ErrorCode::FileUnreadable);
    assert!(std::error::Error::source(&failure).is_some());
}
