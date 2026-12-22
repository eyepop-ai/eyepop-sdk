//! How a Run ends: a caller's cancel wins, then the failure of the caller's stream, then the cause.

use super::error::Error;
use super::io::{Outcome, Output};
use super::run_messages;
use super::state::{OpenSource, SendState, StopCause};
use super::step::Step;
use super::timers::TimerKind;
use crate::protocol::EndMessageReason;

pub(super) fn close_run(step: &mut Step, source: &OpenSource, cause: Option<Error>) {
    if source.accepted && !step.state.waiting.contains(&source.id) {
        step.slot_freed = true;
    }
    let outcome = match (&source.stop, cause) {
        (Some(StopCause::Cancelled), _) | (None, None) => Outcome::Ended,
        (Some(StopCause::StreamFailed(failure)), _) => Outcome::StreamFailed(failure.clone()),
        (None, Some(error)) => Outcome::Failed(error),
    };
    if let Outcome::Failed(error) = &outcome {
        step.state.diagnostics.failed(error.clone());
    }
    step.emit(Output::CloseRun {
        run_id: source.id.clone(),
        outcome,
    });
}

/// Also tells a source that is stopping that it stopped, since the server will not.
pub(super) fn end_run(step: &mut Step, source: &OpenSource, cause: Option<Error>) {
    if source.is_stopping() {
        step.deliver(
            &source.id,
            run_messages::end(&source.id, EndMessageReason::Stopped),
        );
    }
    close_run(step, source, cause);
}

/// Ends the Run and forgets its source, with its timer, its uploads and its place in the waiting list.
pub(super) fn end_source(step: &mut Step, id: &str, cause: Option<Error>) {
    if let Some(source) = step.state.source(id).cloned() {
        end_run(step, &source, cause);
        // The delay of the resend stopped the healthy clock, and nothing else would start it again.
        if source.send == SendState::AwaitingResend {
            step.state.series.healthy_since = Some(step.now());
        }
        step.state.sources.retain(|source| source.id != id);
        step.state.waiting.remove(id);
        step.cancel(&TimerKind::Resend(id.to_string()));
        if step.state.waiting.is_empty() {
            step.cancel(&TimerKind::Waiting);
        }
        stop_uploads(step, id);
    }
}

pub(super) fn stop_uploads(step: &mut Step, id: &str) {
    let next = step.state.uploads.remove(step.state.epoch, id);
    step.outputs.extend(next);
}
