use std::pin::Pin;
use std::sync::Arc;
use std::time::Duration;

use bytes::Bytes;
use reqwest::header::{HeaderMap, RETRY_AFTER, USER_AGENT};
use reqwest::multipart::Form;
use reqwest::{Request, RequestBuilder, Response, Url, redirect};
use serde::de::DeserializeOwned;

use crate::refusal::refusal_of;
use crate::{Error, ErrorCode};

pub(crate) type BoxFuture<Output> = Pin<Box<dyn Future<Output = Output> + Send>>;

pub(crate) type Execute =
    Arc<dyn Fn(reqwest::Client, Request) -> BoxFuture<reqwest::Result<Response>> + Send + Sync>;

pub(crate) struct Http {
    pub(crate) client: reqwest::Client,
    /// A socket is opened by an HTTP/1.1 upgrade, which a client that may pick HTTP/2 cannot do.
    pub(crate) socket_client: reqwest::Client,
    pub(crate) execute: Execute,
    pub(crate) user_agent: Option<String>,
}

pub(crate) fn new_http(execute: Execute, user_agent: Option<String>) -> Result<Http, Error> {
    let client_builder = reqwest::Client::builder();
    let client = client_builder.build().map_err(lost)?;
    // A redirect would carry the token, which is in the subprotocols, to another host.
    let no_redirects = redirect::Policy::none();
    let socket_client_builder = reqwest::Client::builder()
        .http1_only()
        .redirect(no_redirects);
    let socket_client = socket_client_builder.build().map_err(lost)?;
    Ok(Http {
        client,
        socket_client,
        execute,
        user_agent,
    })
}

pub(crate) struct Post<'a> {
    pub(crate) url: Url,
    pub(crate) bearer: &'a str,
    pub(crate) form: Option<Form>,
}

impl Http {
    pub(crate) async fn post<Answer: DeserializeOwned>(
        &self,
        post: Post<'_>,
    ) -> Result<Answer, Error> {
        let builder = self.client.post(post.url);
        let complete = match post.form {
            Some(form) => builder.multipart(form),
            None => builder,
        };
        let response = self.send(complete, post.bearer, "error").await?;
        let answer_bytes = response.bytes().await.map_err(lost)?;
        answer_of(&answer_bytes)
    }

    pub(crate) async fn get(&self, url: Url, bearer: &str) -> Result<Response, Error> {
        let builder = self.client.get(url);
        self.send(builder, bearer, "reason").await
    }

    async fn send(
        &self,
        builder: RequestBuilder,
        bearer: &str,
        code_field: &str,
    ) -> Result<Response, Error> {
        let is_sendable = bearer.as_bytes().iter().all(u8::is_ascii_graphic);
        if !is_sendable {
            let unsendable = Error::own(ErrorCode::Unauthorized);
            return Err(unsendable);
        }
        let authorized = builder.bearer_auth(bearer);
        let named = match &self.user_agent {
            Some(user_agent) => authorized.header(USER_AGENT, user_agent),
            None => authorized,
        };
        let request = named.build().map_err(unsendable)?;
        let client = self.client.clone();
        let response = (self.execute)(client, request).await.map_err(lost)?;
        if response.status().is_success() {
            return Ok(response);
        }
        Err(refusal_from(code_field, response).await)
    }
}

pub(crate) async fn refusal_from(code_field: &str, response: Response) -> Error {
    let status = response.status().as_u16();
    let retry_after_seconds = retry_after_seconds_of(response.headers());
    let body = response.bytes().await;
    let refusal = refused(code_field, status, body);
    let answered_refusal = refusal.answered_with(status);
    let retry_after = Duration::from_secs(retry_after_seconds.into());
    answered_refusal.asking_to_wait(retry_after)
}

fn retry_after_seconds_of(headers: &HeaderMap) -> u32 {
    let header = headers.get(RETRY_AFTER);
    let text = header.and_then(|value| value.to_str().ok());
    // EyePop sends whole seconds. A value it does not send must not hide the refusal itself.
    let seconds = text.and_then(|written| written.parse().ok());
    seconds.unwrap_or_default()
}

fn refused(code_field: &str, status: u16, body: reqwest::Result<Bytes>) -> Error {
    match body {
        Ok(refusal_bytes) => {
            let text = String::from_utf8_lossy(&refusal_bytes);
            refusal_of(code_field, status, &text)
        }
        Err(cause) => {
            let refusal = refusal_of(code_field, status, "");
            refusal.caused_by(cause)
        }
    }
}

pub(crate) fn answer_of<Answer: DeserializeOwned>(body: &Bytes) -> Result<Answer, Error> {
    serde_json::from_slice(body).map_err(not_understood)
}

pub(crate) fn not_understood(cause: serde_json::Error) -> Error {
    Error::own(ErrorCode::UnexpectedAnswer).caused_by(cause)
}

pub(crate) fn unsendable(cause: reqwest::Error) -> Error {
    Error::own(ErrorCode::InvalidRequest).caused_by(cause)
}

pub(crate) fn lost(cause: reqwest::Error) -> Error {
    let code = if cause.is_timeout() {
        ErrorCode::TimedOut
    } else {
        ErrorCode::ConnectionFailed
    };
    Error::own(code).caused_by(cause)
}
