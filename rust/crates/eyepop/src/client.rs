use std::path::PathBuf;
use std::sync::Arc;
use std::{env, io};

use tokio_tungstenite::connect_async;
use tokio_tungstenite::tungstenite::handshake::client::Request;
use tokio_tungstenite::tungstenite::{self, client::IntoClientRequest, http::HeaderValue};

use crate::http::{BoxFuture, Execute, Http, new_http, retry_after_seconds_of};
use crate::local_file::{ReadFile, bytes_of};
use crate::photo_answer::result_of;
use crate::pipeline_api::upload_photo;
use crate::refusal::refusal_of;
use crate::retry::{Random, retrying, try_once};
use crate::run_event::Report;
use crate::settings::{Settings, settings_from};
use crate::socket::{OpenWebSocket, Socket, WebSocket};
use crate::token_store::TokenStore;
use crate::{Config, Error, ErrorCode, IntoRun, Photo, PopInput, Run, Source};

#[cfg(test)]
mod tests;

#[derive(Clone)]
pub struct Client {
    state: Arc<State>,
}

struct State {
    settings: Result<Settings, Error>,
    http: Result<Http, Error>,
    open_web_socket: OpenWebSocket,
    read_file: ReadFile,
    tokens: TokenStore,
    random: Random,
}

pub(crate) struct Service<'a> {
    pub(crate) settings: &'a Settings,
    pub(crate) http: &'a Http,
    pub(crate) tokens: &'a TokenStore,
}

pub(crate) struct Dependencies<Environment> {
    pub(crate) environment: Environment,
    pub(crate) execute: Execute,
    pub(crate) open_web_socket: OpenWebSocket,
    pub(crate) read_file: ReadFile,
    pub(crate) random: Random,
}

impl Client {
    pub fn new() -> Self {
        let from_environment = Config::default();
        Self::with_config(from_environment)
    }

    pub fn with_config(config: Config) -> Self {
        let dependencies = Dependencies {
            environment: environment_value,
            execute: Arc::new(send_over_network),
            open_web_socket: Arc::new(connect_over_network),
            read_file: Arc::new(read_from_disk),
            random: Arc::new(fastrand::f64),
        };
        Self::with_dependencies(config, dependencies)
    }

    pub(crate) fn with_dependencies<Environment: Fn(&str) -> Option<String>>(
        config: Config,
        dependencies: Dependencies<Environment>,
    ) -> Self {
        let user_agent = config.user_agent.clone();
        let settings = settings_from(config, dependencies.environment);
        let http = new_http(dependencies.execute, user_agent);
        let state = State {
            settings,
            http,
            open_web_socket: dependencies.open_web_socket,
            read_file: dependencies.read_file,
            tokens: TokenStore::default(),
            random: dependencies.random,
        };
        Self {
            state: Arc::new(state),
        }
    }

    pub fn run<Given: IntoRun>(
        &self,
        pop: impl Into<PopInput>,
        source: Given,
    ) -> Run<Given::Output> {
        let client = self.clone();
        let whole_pop = pop.into();
        source.into_run(client, whole_pop)
    }

    pub(crate) fn service(&self) -> Result<Service<'_>, Error> {
        let settings = self.state.settings.as_ref().map_err(Error::clone)?;
        let http = self.state.http.as_ref().map_err(Error::clone)?;
        let tokens = &self.state.tokens;
        Ok(Service {
            settings,
            http,
            tokens,
        })
    }

    pub(crate) fn random(&self) -> &Random {
        &self.state.random
    }

    pub(crate) async fn send_photo(
        &self,
        pop: PopInput,
        photo: Photo,
        report: &Report,
    ) -> Result<crate::Result, Error> {
        let Service {
            settings,
            http,
            tokens,
        } = self.service()?;
        let image = bytes_of(&photo.image, &self.state.read_file).await?;
        let upload = |token: String| upload_photo(http, settings, token, &pop, image.clone());
        let attempt = || {
            let sending = tokens.with_token(http, settings, &upload);
            try_once(settings.try_timeout, sending)
        };
        let answer = retrying(settings.timeout, self.random(), report, attempt).await?;
        let source = Source::Photo(photo);
        result_of(source, answer)
    }

    pub(crate) async fn open_socket(&self) -> Result<Socket, Error> {
        let Service {
            settings,
            http,
            tokens,
        } = self.service()?;
        let user_agent = http.user_agent.as_deref();
        let open = |token: String| async move {
            let request = socket_request(settings, user_agent, &token)?;
            let web_socket = (self.state.open_web_socket)(request)
                .await
                .map_err(not_opened)?;
            let client = self.clone();
            let refuse_the_token = move || client.state.tokens.refuse(token);
            Ok(Socket::over(web_socket, refuse_the_token))
        };
        tokens.with_token(http, settings, open).await
    }
}

fn socket_request(
    settings: &Settings,
    user_agent: Option<&str>,
    token: &str,
) -> Result<Request, Error> {
    let mut url = settings.pipeline_url.clone();
    url.set_path("/api/v1/pipeline");
    url.set_query(None);
    let socket_scheme = if url.scheme() == "http" { "ws" } else { "wss" };
    let socket_url = url.as_str().replacen(url.scheme(), socket_scheme, 1);
    let mut request = socket_url.into_client_request().map_err(not_opened)?;
    let subprotocols = format!("eyepop.v1, eyepop.bearer.{token}");
    // A token that cannot go in a header is not one EyePop made. It stays out of the error.
    let subprotocols =
        HeaderValue::from_str(&subprotocols).map_err(|_| Error::own(ErrorCode::Unauthorized))?;
    let headers = request.headers_mut();
    headers.insert("Sec-WebSocket-Protocol", subprotocols);
    if let Some(user_agent) = user_agent {
        let user_agent = HeaderValue::from_str(user_agent)
            .map_err(|cause| Error::own(ErrorCode::InvalidRequest).caused_by(cause))?;
        headers.insert("User-Agent", user_agent);
    }
    Ok(request)
}

fn not_opened(failure: tungstenite::Error) -> Error {
    match failure {
        tungstenite::Error::Http(response) => {
            let status = response.status().as_u16();
            let body = response.body().as_deref().unwrap_or_default();
            let refusal_text = String::from_utf8_lossy(body);
            let retry_after_seconds = retry_after_seconds_of(response.headers());
            let refusal = refusal_of(status, &refusal_text).answered_with(status);
            refusal.asking_to_wait(retry_after_seconds)
        }
        cause => Error::own(ErrorCode::ConnectionFailed).caused_by(cause),
    }
}

fn environment_value(name: &str) -> Option<String> {
    let value = env::var_os(name)?;
    let text = value.to_string_lossy().into_owned();
    Some(text)
}

fn send_over_network(
    client: reqwest::Client,
    request: reqwest::Request,
) -> BoxFuture<reqwest::Result<reqwest::Response>> {
    let sending = async move { client.execute(request).await };
    Box::pin(sending)
}

fn connect_over_network(request: Request) -> BoxFuture<tungstenite::Result<Box<dyn WebSocket>>> {
    let connecting = async move {
        let (web_socket, _) = connect_async(request).await?;
        let boxed_web_socket: Box<dyn WebSocket> = Box::new(web_socket);
        Ok(boxed_web_socket)
    };
    Box::pin(connecting)
}

fn read_from_disk(path: PathBuf) -> BoxFuture<io::Result<Vec<u8>>> {
    let reading = tokio::fs::read(path);
    Box::pin(reading)
}

impl Default for Client {
    fn default() -> Self {
        Self::new()
    }
}
