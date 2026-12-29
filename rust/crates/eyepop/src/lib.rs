//! EyePop SDK for Rust.

/// The wire types of the pipeline API, generated from its protocol schema.
#[rustfmt::skip]
#[allow(clippy::all)]
pub mod protocol;

mod account_jwt;
mod client;
mod config;
mod error;
mod error_code;
mod http;
mod local_file;
mod photo;
mod photo_answer;
mod pipeline_api;
mod pop;
mod refusal;
mod result;
mod run;
mod settings;
mod status_state;
mod token_store;

pub use client::Client;
pub use config::Config;
pub use error::Error;
pub use error_code::ErrorCode;
pub use photo::{Photo, Source};
pub use protocol::Pop;
pub use result::Result;
pub use run::{IntoRun, Run};
pub use status_state::StatusState;

/// Version of this SDK, stamped from the release tag.
pub fn version() -> &'static str {
    env!("CARGO_PKG_VERSION")
}
