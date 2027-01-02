use std::path::PathBuf;
use std::sync::Arc;
use std::{env, fmt, io};

use crate::http::{BoxFuture, Execute, Http, new_http};
use crate::local_file::{ReadFile, bytes_of};
use crate::photo_answer::result_of;
use crate::pipeline_api::upload_photo;
use crate::retry::{Random, retrying, try_once};
use crate::settings::{Settings, settings_from};
use crate::token_store::TokenStore;
use crate::{Config, Error, IntoRun, Photo, PopInput, Recording, Run, Source};

#[cfg(test)]
mod tests;

#[derive(Clone)]
pub struct Client {
    state: Arc<State>,
}

struct State {
    settings: Result<Settings, Error>,
    http: Result<Http, Error>,
    read_file: ReadFile,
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

    pub(crate) async fn send_photo(
        &self,
        pop: PopInput,
        photo: Photo,
    ) -> Result<crate::Result, Error> {
        let Service {
            settings,
            http,
            tokens,
            random,
        } = self.service()?;
        let image = bytes_of(&photo.image, &self.state.read_file).await?;
        let upload = |token: String| upload_photo(http, settings, token, &pop, image.clone());
        let attempt = || {
            let sending = tokens.with_token(http, settings, &upload);
            try_once(settings.try_timeout, sending)
        };
        let answer = retrying(settings.timeout, random, attempt).await?;
        let source = Source::Photo(photo);
        result_of(source, answer)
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

fn read_from_disk(path: PathBuf) -> BoxFuture<io::Result<Vec<u8>>> {
    let reading = tokio::fs::read(path);
    Box::pin(reading)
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
