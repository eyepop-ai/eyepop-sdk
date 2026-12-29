#[rustfmt::skip]
#[allow(dead_code, clippy::all)]
mod protocol;

mod error_code;
mod status_state;

pub use error_code::ErrorCode;
pub use status_state::StatusState;

/// Version of this SDK, stamped from the release tag.
pub fn version() -> &'static str {
    env!("CARGO_PKG_VERSION")
}
