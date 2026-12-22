//! The SDK's decisions as pure functions: no I/O, clock, environment or randomness. Time and random arrive as arguments.

#![cfg_attr(
    not(test),
    deny(
        clippy::arithmetic_side_effects,
        clippy::expect_used,
        clippy::indexing_slicing,
        clippy::panic,
        clippy::string_slice,
        clippy::unreachable,
        clippy::unwrap_used
    )
)]

pub(crate) mod ability;
pub(crate) mod backoff;
pub(crate) mod config;
mod credential;
mod diagnostics;
pub(crate) mod dispatch;
pub(crate) mod error;
pub(crate) mod frame_codec;
pub(crate) mod io;
mod liveness;
pub(crate) mod machine;
mod reconnect;
mod reconnect_series;
pub(crate) mod retry_after;
mod room;
mod run_ending;
mod run_messages;
mod sending;
pub(crate) mod settings;
pub(crate) mod source;
pub(crate) mod state;
mod step;
pub(crate) mod supervision;
mod timers;
mod uploads;
mod waiting_list;

#[cfg(test)]
mod tests;
