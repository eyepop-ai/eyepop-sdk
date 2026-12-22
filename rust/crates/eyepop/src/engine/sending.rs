//! Puts a source on the socket, the first time and again.

use super::backoff;
use super::frame_codec;
use super::io::Output;
use super::run_ending::stop_uploads;
use super::source::{Media, Member, UploadContent};
use super::state::SendState;
use super::step::Step;
use super::timers::TimerKind;
use crate::protocol::Command;

const COMBINED_LIMIT: u64 = 8 * 1024 * 1024;

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub(super) enum Send {
    First,
    /// The head of the waiting list waits for the answer to this one.
    Again,
}

pub(super) fn start(step: &mut Step, id: &str, send: Send) {
    let epoch = step.state.epoch;
    let Some(source) = step.state.source_mut(id) else {
        return;
    };
    source.send = match send {
        Send::First => SendState::Sent,
        Send::Again => SendState::SentAgain,
    };
    let header = source.source.command(id);
    let media = source.source.media.clone();
    match &media {
        Media::Upload(upload) => match (&upload.content, upload.content.length()) {
            (UploadContent::Bytes(bytes), Some(length)) if length <= COMBINED_LIMIT => {
                return step.emit(Output::Send(frame_codec::combined(&header, bytes)));
            }
            (UploadContent::Stream { .. }, Some(length)) if length <= COMBINED_LIMIT => {
                let read = step.state.uploads.read_whole(epoch, header, length);
                return step.emit(read);
            }
            (_, length) => step.state.uploads.add_chunked(id, None, length),
        },
        Media::Group(members) => {
            for (index, member) in (0..).zip(members) {
                if let Member::Upload(upload) = member {
                    let length = upload.content.length();
                    step.state.uploads.add_chunked(id, Some(index), length);
                }
            }
        }
        Media::Url(_) | Media::Asset(_) => {}
    }
    step.send(&Command::SetSource(header));
}

pub(super) fn schedule_resend(step: &mut Step, id: &str) {
    let attempt = step.attempt();
    let series_start = step.series_start();
    let delay = backoff::delay(attempt, step.moment.random, &step.state.settings);
    step.arm(TimerKind::Resend(id.to_string()), delay);
    step.state.series.resend_scheduled(attempt, series_start);
    if let Some(source) = step.state.source_mut(id) {
        source.send = SendState::AwaitingResend;
    }
    stop_uploads(step, id);
}

pub(super) fn resend(step: &mut Step, id: &str) {
    let now = step.now();
    let state = &mut step.state;
    let waits = state.waiting.contains(id);
    let is_head_out = state.waiting.is_probe(id);
    let Some(source) = state.source_mut(id) else {
        return;
    };
    // The waiting list may have sent it as the head before its delay ran out.
    if source.send != SendState::AwaitingResend {
        return;
    }
    source.send = SendState::Sent;
    state.series.healthy_since = Some(now);
    if !waits {
        start(step, id, Send::Again);
    } else if is_head_out {
        // The head is gated by being the probe. Marked as sent again, it would wait for itself.
        start(step, id, Send::First);
    }
    // Only the head is sent from the waiting list, so any other waiter goes in its turn.
}
