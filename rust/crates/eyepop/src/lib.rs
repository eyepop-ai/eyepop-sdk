#[rustfmt::skip]
#[allow(clippy::all)]
pub mod protocol;

mod account_jwt;
mod client;
mod config;
mod error;
mod error_code;
mod frame_options;
mod http;
mod local_file;
mod photo;
mod photo_answer;
mod pipeline_api;
mod pop;
mod recording;
mod refusal;
mod result;
mod retry;
mod run;
mod settings;
mod status_state;
mod token_store;

pub use client::Client;
pub use config::Config;
pub use error::Error;
pub use error_code::ErrorCode;
pub use frame_options::{FrameBox, FrameOptions};
pub use photo::{Photo, Source};
pub use pop::PopInput;
pub use protocol::{DatasetStatus, Pop};
pub use recording::{Recording, RecordingClip, RecordingFrame, RecordingRange};
pub use result::Result;
pub use run::{IntoRun, Run};
pub use status_state::StatusState;

pub fn version() -> &'static str {
    env!("CARGO_PKG_VERSION")
}
