use std::path::PathBuf;
use std::sync::Arc;
use std::{env, fmt, io};

use serde_json::json;

use crate::http::{BoxFuture, Execute, Http, new_http, refusal_from};
use crate::local_file::{ByteStream, OpenFile, bytes_of};
use crate::open_source::{failure_in, next_answer};
use crate::photo::Image;
use crate::photo_answer::{PhotoAnswer, result_of};
use crate::photo_sender::PhotoSender;
use crate::pipeline_api::{photo_request, upload_photo};
use crate::retry::{Random, retrying, try_once};
use crate::run::sealed::Connected;
use crate::run_event::Report;
use crate::settings::{Settings, settings_from};
use crate::socket::Socket;
use crate::socket_opening::{OpenWebSocket, Opened, open_over_network, socket_request};
use crate::token_store::TokenStore;
use crate::{Config, Error, IntoRun, Photo, Pipeline, PopInput, Recording, Run, Source};

#[cfg(test)]
mod tests;

const POP_ID: &str = "pop";

#[derive(Clone)]
pub struct Client {
    state: Arc<State>,
}

struct State {
    settings: Result<Settings, Error>,
    http: Result<Http, Error>,
    open_web_socket: OpenWebSocket,
    open_file: OpenFile,
    tokens: TokenStore,
    random: Random,
}

pub(crate) struct Service<'a> {
    pub(crate) settings: &'a Settings,
    pub(crate) http: &'a Http,
    pub(crate) tokens: &'a TokenStore,
    pub(crate) random: &'a Random,
}

pub(crate) struct Dependencies<Environment> {
    pub(crate) environment: Environment,
    pub(crate) execute: Execute,
    pub(crate) open_web_socket: OpenWebSocket,
    pub(crate) open_file: OpenFile,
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
            open_web_socket: Arc::new(open_over_network),
            open_file: Arc::new(open_from_disk),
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
            open_file: dependencies.open_file,
            tokens: TokenStore::default(),
            random: dependencies.random,
        };
        Self {
            state: Arc::new(state),
        }
    }

    /// Only a run of photos can be awaited. A plain string or path is a video or a livestream, even
    /// `photo.jpg`: for a photo, pass `Photo::file` or `Photo::url`.
    pub fn run<Given: IntoRun>(
        &self,
        pop: impl Into<PopInput>,
        source: Given,
    ) -> Run<Given::Output> {
        let connected = Connected {
            client: self.clone(),
            pop: pop.into(),
            pipeline: None,
        };
        source.into_run(connected)
    }

    pub fn connect(&self, pop: impl Into<PopInput>) -> Pipeline {
        let client = self.clone();
        let whole_pop = pop.into();
        Pipeline::new(client, whole_pop)
    }

    pub fn recording(&self, media_id: impl Into<String>) -> Recording {
        let client = self.clone();
        let whole_media_id = media_id.into();
        Recording::new(client, whole_media_id)
    }

    pub(crate) fn service(&self) -> Result<Service<'_>, Error> {
        let settings = self.state.settings.as_ref().map_err(Error::clone)?;
        let http = self.state.http.as_ref().map_err(Error::clone)?;
        let State { tokens, random, .. } = &*self.state;
        Ok(Service {
            settings,
            http,
            tokens,
            random,
        })
    }

    pub(crate) fn open_file(&self) -> &OpenFile {
        &self.state.open_file
    }

    pub(crate) async fn send_photo(
        &self,
        pop: PopInput,
        photo: Photo,
        report: &Report,
    ) -> Result<crate::Result, Error> {
        let local_image = match &photo.image {
            Image::Local(local_image) if !photo.options.records() => local_image,
            // The plain request cannot carry it, so it goes over a socket of its own.
            _ => {
                let sender = PhotoSender::new(self.clone(), pop, Arc::default());
                let mut answer = PhotoAnswer::default();
                return sender.send(&photo, report, &mut answer).await;
            }
        };
        let Service {
            settings,
            http,
            tokens,
            random,
        } = self.service()?;
        let image = bytes_of(local_image, &self.state.open_file).await?;
        let request_json = photo_request(&pop, &photo.options)?;
        let upload =
            |token: String| upload_photo(http, settings, token, &request_json, image.clone());
        let attempt = || {
            let sending = tokens.with_token(http, settings, &upload);
            try_once(settings.try_timeout, sending)
        };
        let answer = retrying(settings.timeout, random, Some(report), attempt).await?;
        let source = Source::Photo(Box::new(photo));
        result_of(source, answer)
    }

    /// A new socket, with its Pop set.
    pub(crate) async fn open_pipeline(&self, pop: &PopInput) -> Result<Socket, Error> {
        let socket = self.open_socket().await?;
        let set_pop = json!({ "type": "setPop", "id": POP_ID, "pop": pop });
        let mut pop_answers = socket.ask(POP_ID, &set_pop).await?;
        let pop_answer = next_answer(&mut pop_answers).await?;
        match failure_in(&pop_answer.message) {
            Some(refusal) => Err(refusal),
            None => Ok(socket),
        }
    }

    pub(crate) async fn open_socket(&self) -> Result<Socket, Error> {
        let Service {
            settings,
            http,
            tokens,
            ..
        } = self.service()?;
        let open = |token: String| async move {
            let request = socket_request(http, settings, &token)?;
            let socket_client = http.socket_client.clone();
            let opened = (self.state.open_web_socket)(socket_client, request).await?;
            let web_socket = match opened {
                Opened::Socket(web_socket) => web_socket,
                Opened::Refused(response) => return Err(refusal_from("error", response).await),
            };
            let client = self.clone();
            let refuse_the_token = move || client.state.tokens.refuse(token);
            Ok(Socket::over(web_socket, refuse_the_token))
        };
        tokens.with_token(http, settings, open).await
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

fn open_from_disk(path: PathBuf) -> BoxFuture<io::Result<ByteStream>> {
    let opening = async move {
        let file = tokio::fs::File::open(path).await?;
        // A folder opens, and would only fail once its upload had begun.
        if file.metadata().await?.is_dir() {
            return Err(io::Error::from(io::ErrorKind::IsADirectory));
        }
        let stream: ByteStream = Box::pin(file);
        Ok(stream)
    };
    Box::pin(opening)
}

impl fmt::Debug for Client {
    fn fmt(&self, formatter: &mut fmt::Formatter) -> fmt::Result {
        formatter.debug_struct("Client").finish_non_exhaustive()
    }
}

impl Default for Client {
    fn default() -> Self {
        Self::new()
    }
}
