use std::pin::Pin;
use std::sync::Arc;
use std::time::Duration;

use bytes::Bytes;
use reqwest::header::USER_AGENT;
use reqwest::multipart::Form;
use reqwest::{Request, Response, Url};
use serde::de::DeserializeOwned;

use crate::refusal::refusal_of;
use crate::{Error, ErrorCode};

pub(crate) type BoxFuture<Output> = Pin<Box<dyn Future<Output = Output> + Send>>;

pub(crate) type Execute =
    Arc<dyn Fn(reqwest::Client, Request) -> BoxFuture<reqwest::Result<Response>> + Send + Sync>;

pub(crate) struct Http {
    pub(crate) client: reqwest::Client,
    pub(crate) execute: Execute,
    pub(crate) user_agent: Option<String>,
}

pub(crate) fn new_http(execute: Execute, user_agent: Option<String>) -> Result<Http, Error> {
    let client_builder = reqwest::Client::builder();
    let client = client_builder.build().map_err(lost)?;
    Ok(Http {
        client,
        execute,
        user_agent,
    })
}

pub(crate) struct Post<'a> {
    pub(crate) url: Url,
    pub(crate) bearer: &'a str,
    pub(crate) form: Option<Form>,
    pub(crate) timeout: Duration,
}

impl Http {
    pub(crate) async fn post<Answer: DeserializeOwned>(
        &self,
        post: Post<'_>,
    ) -> Result<Answer, Error> {
        let is_sendable = post.bearer.as_bytes().iter().all(u8::is_ascii_graphic);
        if !is_sendable {
            let unsendable = Error::own(ErrorCode::Unauthorized);
            return Err(unsendable);
        }
        let builder = self.client.post(post.url);
        let authorized = builder.bearer_auth(post.bearer).timeout(post.timeout);
        let named = match &self.user_agent {
            Some(user_agent) => authorized.header(USER_AGENT, user_agent),
            None => authorized,
        };
        let complete = match post.form {
            Some(form) => named.multipart(form),
            None => named,
        };
        let request = complete.build().map_err(lost)?;
        let client = self.client.clone();
        let response = (self.execute)(client, request).await.map_err(lost)?;
        let status = response.status();
        let body = response.bytes().await;
        if status.is_success() {
            let answer_bytes = body.map_err(lost)?;
            return answer_of(&answer_bytes);
        }
        let status_number = status.as_u16();
        let refusal = refused(status_number, body);
        Err(refusal.answered_with(status_number))
    }
}

fn refused(status: u16, body: reqwest::Result<Bytes>) -> Error {
    match body {
        Ok(refusal_bytes) => {
            let text = String::from_utf8_lossy(&refusal_bytes);
            refusal_of(status, &text)
        }
        Err(cause) => {
            let refusal = refusal_of(status, "");
            refusal.caused_by(cause)
        }
    }
}

fn answer_of<Answer: DeserializeOwned>(body: &Bytes) -> Result<Answer, Error> {
    serde_json::from_slice(body).map_err(not_understood)
}

pub(crate) fn not_understood(cause: serde_json::Error) -> Error {
    Error::own(ErrorCode::UnexpectedAnswer).caused_by(cause)
}

fn lost(cause: reqwest::Error) -> Error {
    let code = if cause.is_timeout() {
        ErrorCode::TimedOut
    } else {
        ErrorCode::ConnectionFailed
    };
    Error::own(code).caused_by(cause)
}
