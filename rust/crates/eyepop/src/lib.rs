#[rustfmt::skip]
#[allow(clippy::all)]
pub mod protocol;

#[cfg(doctest)]
mod documentation {
    #[doc = include_str!("../README.md")]
    struct CrateReadme;
    #[doc = include_str!("../../../../docs/gitbook/rust/README.md")]
    struct Guide;
    #[doc = include_str!("../../../../docs/gitbook/rust/inference.md")]
    struct RunningInference;
    #[doc = include_str!("../../../../docs/gitbook/rust/composable-pops.md")]
    struct ComposablePops;
    #[doc = include_str!("../../../../docs/gitbook/rust/configuration.md")]
    struct Configuration;
}

mod account_jwt;
mod client;
mod config;
mod error;
mod error_code;
mod frame_options;
mod http;
mod list_run;
mod local_file;
mod media;
mod media_run;
mod open_source;
mod photo;
mod photo_answer;
mod photo_origin;
mod photo_sender;
mod pipeline;
mod pipeline_api;
mod playback;
mod pop;
mod recording;
mod refusal;
mod relay;
mod result;
mod retry;
mod room;
mod run;
mod run_event;
mod server_message;
mod settings;
mod shared_socket;
mod socket;
mod socket_opening;
mod source_options;
mod status_state;
mod token_store;
mod upload;
mod uploader;

pub use client::Client;
pub use config::Config;
pub use error::Error;
pub use error_code::ErrorCode;
pub use frame_options::{FrameBox, FrameOptions};
pub use media::Media;
pub use photo::{Photo, Source};
pub use pipeline::Pipeline;
pub use pop::PopInput;
pub use protocol::{DatasetStatus, Pop};
pub use recording::{Recording, RecordingClip, RecordingFrame, RecordingRange};
pub use result::Result;
pub use run::{IntoRun, Run};
pub use run_event::{RunEnd, RunEndReason, RunEvent, Status};
pub use source_options::SourceOptions;
pub use status_state::StatusState;

pub fn version() -> &'static str {
    env!("CARGO_PKG_VERSION")
}
