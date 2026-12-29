use std::path::PathBuf;
use std::sync::Arc;
use std::{env, io};

use crate::http::{BoxFuture, Execute, Http, new_http};
use crate::local_file::{ReadFile, bytes_of};
use crate::photo_answer::result_of;
use crate::pipeline_api::upload_photo;
use crate::settings::{Settings, settings_from};
use crate::token_store::TokenStore;
use crate::{Config, Error, IntoRun, Photo, Pop, Run, Source};

#[cfg(test)]
mod tests;

/// The EyePop SDK. Cloning is cheap, and clones share one token and one HTTP client.
#[derive(Clone)]
pub struct Client {
    state: Arc<State>,
}

struct State {
    settings: Result<Settings, Error>,
    http: Result<Http, Error>,
    read_file: ReadFile,
    tokens: TokenStore,
}

pub(crate) struct Dependencies<Environment> {
    pub(crate) environment: Environment,
    pub(crate) execute: Execute,
    pub(crate) read_file: ReadFile,
}

impl Client {
    /// A client with the settings of the environment, such as `EYEPOP_API_KEY`. A missing or
    /// wrong setting is the error of each run.
    pub fn new() -> Self {
        let from_environment = Config::default();
        Self::with_config(from_environment)
    }

    /// A client with these settings. What `config` leaves out comes from the environment, which
    /// is read now.
    pub fn with_config(config: Config) -> Self {
        let dependencies = Dependencies {
            environment: environment_value,
            execute: Arc::new(send_over_network),
            read_file: Arc::new(read_from_disk),
        };
        Self::with_dependencies(config, dependencies)
    }

    pub(crate) fn with_dependencies<Environment: Fn(&str) -> Option<String>>(
        config: Config,
        dependencies: Dependencies<Environment>,
    ) -> Self {
        let settings = settings_from(config, dependencies.environment);
        let http = new_http(dependencies.execute);
        let state = State {
            settings,
            http,
            read_file: dependencies.read_file,
            tokens: TokenStore::default(),
        };
        Self {
            state: Arc::new(state),
        }
    }

    /// Finds what the Pop asks for in a source. Await the run of a photo for its
    /// [`Result`](crate::Result).
    ///
    /// ```no_run
    /// # async fn example() -> std::result::Result<(), eyepop::Error> {
    /// let eyepop = eyepop::Client::new();
    /// let photo = eyepop::Photo::file("photo.jpg");
    /// let result = eyepop.run("eyepop.person:latest", photo).await?;
    /// # Ok(())
    /// # }
    /// ```
    pub fn run<Given: IntoRun>(&self, pop: impl Into<Pop>, source: Given) -> Run<Given::Output> {
        let client = self.clone();
        let whole_pop = pop.into();
        source.into_run(client, whole_pop)
    }

    pub(crate) async fn send_photo(&self, pop: Pop, photo: Photo) -> Result<crate::Result, Error> {
        let State {
            settings,
            http,
            read_file,
            tokens,
        } = &*self.state;
        let settings = settings.as_ref().map_err(Error::clone)?;
        let http = http.as_ref().map_err(Error::clone)?;
        let image = bytes_of(&photo.image, read_file).await?;
        let token = tokens.token(http, settings).await?;
        let answer = upload_photo(http, settings, &token, &pop, image).await?;
        let source = Source::Photo(photo);
        let result = result_of(source, answer);
        Ok(result)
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

impl Default for Client {
    fn default() -> Self {
        Self::new()
    }
}
