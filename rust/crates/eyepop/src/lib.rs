#[rustfmt::skip]
#[allow(dead_code, clippy::all)]
mod protocol;

/// Version of this SDK, stamped from the release tag.
pub fn version() -> &'static str {
    env!("CARGO_PKG_VERSION")
}
