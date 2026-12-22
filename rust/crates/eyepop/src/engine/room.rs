//! What happens to a source the server has no room for. Only the head of the waiting list is sent, when a slot may be free.

use super::backoff;
use super::error::{Error, ErrorKind};
use super::run_ending::{end_source, stop_uploads};
use super::run_messages;
use super::sending::{Send, start};
use super::state::{Phase, SendState};
use super::step::Step;
use super::timers::TimerKind;
use super::waiting_list::Standing;
use crate::protocol::EndMessageReason;

pub(super) fn queue_full(message: &str) -> Error {
    Error {
        error: Some("queue_full".to_string()),
        ..Error::new(ErrorKind::CommandRejected, message)
    }
}

pub(super) fn is_full(step: &Step) -> bool {
    step.state.waiting.len() >= step.state.settings.waiting_limit
}

pub(super) fn enqueue(step: &mut Step, id: &str, standing: Standing) {
    let position = step.state.waiting.join(id, standing, step.moment.elapsed);
    let waiting = step.state.waiting.len();
    step.deliver(id, run_messages::queued(position, waiting));
}

/// The server refused the source with `queue_full`.
pub(super) fn refused(step: &mut Step, id: &str) {
    let is_waiting = step.state.waiting.contains(id);
    // Only the head is sent from the list, so a refusal of any other waiter answers nothing.
    if is_waiting && !step.state.waiting.is_probe(id) {
        return;
    }
    let is_full = is_full(step);
    let Some(source) = step.state.source_mut(id) else {
        return;
    };
    let standing = if source.accepted {
        Standing::Returned
    } else {
        Standing::Newcomer
    };
    // The limit is for sources the server never held.
    if !is_waiting && standing == Standing::Newcomer && is_full {
        return end_source(step, id, Some(queue_full("the waiting list is full")));
    }
    source.send = SendState::Sent;
    if is_waiting {
        step.state.waiting.probe = None;
    }
    stop_uploads(step, id);
    if !is_waiting {
        enqueue(step, id, standing);
    }
    wait_for_room(step);
}

fn wait_for_room(step: &mut Step) {
    if step.state.waiting.probe.is_some() || step.state.timers.is_armed(&TimerKind::Waiting) {
        return;
    }
    end_expired(step);
    let state = &mut step.state;
    if state.waiting.is_empty() {
        return;
    }
    let backoff = backoff::delay(state.waiting.attempt, step.moment.random, &state.settings);
    let delay = state
        .waiting
        .waiters
        .iter()
        .filter(|waiter| {
            !state
                .sources
                .iter()
                .any(|s| s.id == waiter.id && s.is_live())
        })
        .map(|waiter| {
            let bound = waiter.since.saturating_add(state.settings.wait_bound);
            bound.saturating_sub(step.moment.elapsed)
        })
        .fold(backoff, |delay, left| delay.min(left));
    state.waiting.attempt = state.waiting.attempt.saturating_add(1);
    step.arm(TimerKind::Waiting, delay);
}

/// Ends the finite sources that waited too long. The head being sent has an answer coming.
pub(super) fn end_expired(step: &mut Step) {
    let state = &step.state;
    let expired: Vec<String> = state
        .waiting
        .waiters
        .iter()
        .filter(|waiter| step.now().saturating_sub(waiter.since) >= state.settings.wait_bound)
        .filter(|waiter| !state.waiting.is_probe(&waiter.id))
        .filter(|waiter| !state.source(&waiter.id).is_some_and(|s| s.is_live()))
        .map(|waiter| waiter.id.clone())
        .collect();
    for id in expired {
        end_source(
            step,
            &id,
            Some(queue_full("the source waited too long for room")),
        );
    }
}

/// Sends the head, unless it is out already or a source sent again has no answer yet.
pub(super) fn try_send_head(step: &mut Step) {
    while step.state.phase == Phase::Open
        && step.state.waiting.probe.is_none()
        && !step
            .state
            .sources
            .iter()
            .any(|source| source.send == SendState::SentAgain)
    {
        let Some(head) = step
            .state
            .waiting
            .waiters
            .first()
            .map(|head| head.id.clone())
        else {
            return;
        };
        // Cancelled while it was being sent, then the socket dropped before the server answered.
        if step
            .state
            .source(&head)
            .is_some_and(|source| source.is_stopping())
        {
            end_source(step, &head, None);
            continue;
        }
        step.state.waiting.probe = Some(head.clone());
        step.cancel(&TimerKind::Waiting);
        return start(step, &head, Send::First);
    }
}

/// The server answered the source or sent a message for it.
pub(super) fn accepted(step: &mut Step, id: &str) {
    if step.state.source_on_server(id).is_none() {
        return;
    }
    if let Some(source) = step.state.source_mut(id) {
        source.send = SendState::Sent;
        source.accepted = true;
    }
    if step.state.waiting.is_probe(id) {
        step.state.waiting.head_accepted(step.moment.elapsed);
        try_send_head(step);
    }
}

/// The server drops the running source and its own queue for a preempting one. The sources waiting here were never in that queue.
pub(super) fn preempted(step: &mut Step) {
    for waiter in step.state.waiting.waiters.clone() {
        if !step
            .state
            .source(&waiter.id)
            .is_some_and(|source| source.is_stopping())
        {
            let preempted = run_messages::end(&waiter.id, EndMessageReason::Preempted);
            step.deliver(&waiter.id, preempted);
        }
        end_source(step, &waiter.id, None);
    }
}

/// The one invariant of the list: with the socket open and sources waiting, an answer is out, the timer is armed, or the head goes
/// now. Checked after every step, so no handler can strand the list.
pub(super) fn keep_moving(step: &mut Step) {
    if step.state.phase != Phase::Open || step.state.waiting.is_empty() {
        return;
    }
    end_expired(step);
    if step.slot_freed || !step.state.timers.is_armed(&TimerKind::Waiting) {
        try_send_head(step);
    }
}
