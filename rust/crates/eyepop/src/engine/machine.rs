//! The Pipeline's decisions as one pure function of state, input and moment. The shell applies the outputs in order.

use super::error::{Error, ErrorKind};
use super::io::{Input, Moment, Outcome, Output, Report, SocketFate};
use super::liveness::Look;
use super::reconnect;
use super::room;
use super::run_ending::{end_source, stop_uploads};
use super::run_messages::RetryCause;
use super::sending::{self, Send, start};
use super::source::Source;
use super::state::{OpenSource, Origin, PendingCommand, Phase, State, StopCause};
use super::step::Step;
use super::supervision::Failure;
use super::timers::{TimerId, TimerKind};
use super::uploads::UploadToken;
use super::waiting_list::Standing;
use crate::protocol::{
    Command, EndMessage, EndMessageReason, ErrorMessage, GetGraph, Message, Ping,
    RetryingMessageReason, RunMessage, SetPop, StopSource,
};
use serde_json::{Map, Value};

pub(crate) fn step(state: State, input: Input, moment: Moment) -> (State, Vec<Output>) {
    if matches!(input, Input::Reported { epoch, .. } if epoch != state.epoch) {
        return (state, Vec::new());
    }
    let mut step = Step::new(state, moment);
    if step.state.phase == Phase::Closed {
        refuse_after_close(&mut step, input);
    } else {
        apply(&mut step, input);
        room::keep_moving(&mut step);
    }
    (step.state, step.outputs)
}

fn refuse_after_close(step: &mut Step, input: Input) {
    match input {
        Input::SetPop(_) | Input::GetGraph { .. } | Input::Ping => {
            let id = issue(step);
            step.fail_command(id, reconnect::closed());
        }
        Input::SetSource(_) => {
            let id = issue(step);
            refuse_run(step, id, reconnect::closed());
        }
        Input::StopSource(_) | Input::Quit | Input::Elapsed(_) | Input::Reported { .. } => {}
    }
}

fn apply(step: &mut Step, input: Input) {
    let raw = Map::new();
    match input {
        Input::SetPop(pop) => {
            let id = issue(step);
            step.state.pop_error = None;
            run_command(step, id.clone(), Command::SetPop(SetPop { id, pop, raw }));
        }
        Input::GetGraph { format, verbose } => {
            let id = issue(step);
            let command = GetGraph {
                id: id.clone(),
                format,
                verbose,
                raw,
            };
            run_command(step, id, Command::GetGraph(command));
        }
        Input::Ping => {
            let id = issue(step);
            run_command(step, id.clone(), Command::Ping(Ping { id, raw }));
        }
        Input::SetSource(source) => open_source(step, source),
        Input::StopSource(id) => cancel_source(step, &id),
        Input::Quit => reconnect::close(step),
        Input::Elapsed(timer) => timer_elapsed(step, timer),
        Input::Reported { report, .. } => hear(step, report),
    }
}

fn hear(step: &mut Step, report: Report) {
    match (step.state.phase, report) {
        (Phase::Connecting, Report::Exchanged { expires_at }) => {
            step.state.credential.exchanged(expires_at);
        }
        (Phase::Connecting, Report::Opened) => reconnect::opened(step),
        (Phase::Connecting | Phase::Open, Report::Failed(failure)) => {
            reconnect::failed(step, failure);
        }
        (Phase::Open, Report::Reading) => wait_for_frame(step),
        (Phase::Open, Report::Received(message)) => {
            step.state.liveness.stop();
            receive(step, *message);
        }
        (Phase::Open, Report::Malformed(malformed)) => {
            step.state.liveness.stop();
            step.state.diagnostics.frame_skipped(malformed.0);
        }
        (
            Phase::Open,
            Report::UploadRead {
                token,
                data,
                stream,
            },
        ) => {
            let epoch = step.state.epoch;
            let outputs = step.state.uploads.bytes_read(epoch, token, &data, stream);
            step.outputs.extend(outputs);
        }
        (Phase::Open, Report::UploadFailed { token, cause }) => {
            stream_failed(step, token, StopCause::StreamFailed(cause));
        }
        // Too late or too early for the phase, such as a message after its socket closed.
        (
            _,
            Report::Exchanged { .. }
            | Report::Opened
            | Report::Failed(_)
            | Report::Reading
            | Report::Received(_)
            | Report::Malformed(_)
            | Report::UploadRead { .. }
            | Report::UploadFailed { .. },
        ) => {}
    }
}

fn issue(step: &mut Step) -> String {
    let id = step.state.new_id();
    step.emit(Output::Issued(id.clone()));
    id
}

fn run_command(step: &mut Step, id: String, command: Command) {
    if let Some(error) = step.state.pop_error.clone() {
        return step.fail_command(id, error);
    }
    if step.state.phase == Phase::Open {
        step.send(&command);
    }
    step.state.pending.push(PendingCommand {
        id,
        command,
        origin: Origin::Caller,
    });
    if step.state.phase == Phase::Idle {
        reconnect::connect_from_idle(step);
    }
}

fn refuse_run(step: &mut Step, run_id: String, error: Error) {
    step.state.diagnostics.failed(error.clone());
    step.emit(Output::CloseRun {
        run_id,
        outcome: Outcome::Failed(error),
    });
}

fn open_source(step: &mut Step, source: Source) {
    let id = issue(step);
    if let Some(error) = step.state.pop_error.clone() {
        return refuse_run(step, id, error);
    }
    if source.options.preempt {
        room::preempted(step);
    }
    let must_wait = !step.state.waiting.is_empty();
    if must_wait && room::is_full(step) {
        return refuse_run(step, id, room::queue_full("the waiting list is full"));
    }
    step.state.sources.push(OpenSource::new(id.clone(), source));
    if must_wait {
        return room::enqueue(step, &id, Standing::Newcomer);
    }
    match step.state.phase {
        Phase::Open => start(step, &id, Send::First),
        Phase::Idle => reconnect::connect_from_idle(step),
        Phase::Connecting | Phase::BackingOff | Phase::Closed => {}
    }
}

fn cancel_source(step: &mut Step, id: &str) {
    let Some(source) = step.state.source_mut(id) else {
        return;
    };
    // After its stream failed it is stopping already: the cancel only changes how its Run ends.
    if source.stop.replace(StopCause::Cancelled).is_none() {
        stop_on_wire(step, id);
    }
}

/// A failure of a read that no upload waits for (a replaced send, a cancelled source) is stale.
fn stream_failed(step: &mut Step, token: UploadToken, failure: StopCause) {
    let Some(id) = step.state.uploads.run_of(token).map(str::to_string) else {
        return;
    };
    if let Some(source) = step.state.source_mut(&id) {
        source.stop.get_or_insert(failure);
        stop_on_wire(step, &id);
    }
}

fn stop_on_wire(step: &mut Step, id: &str) {
    let state = &mut step.state;
    let awaits_resend = state.source_on_server(id).is_none();
    if state.phase == Phase::Open
        && !awaits_resend
        && !state.waiting.holds_back(id)
        && !state.uploads.is_unsent(id)
    {
        step.send(&Command::StopSource(StopSource {
            id: id.to_string(),
            raw: Map::new(),
        }));
        return stop_uploads(step, id);
    }
    // The server does not hold the source, so it will never answer with an end.
    end_source(step, id, None);
}

fn receive(step: &mut Step, message: Message) {
    match message {
        Message::Result(result) => answered(step, &result.id, result.to_json()),
        Message::Pong(pong) => answered(step, &pong.id, pong.to_json()),
        Message::Send(send) => grant(step, &send.id, send.member, send.credit),
        Message::Credit(credit) => grant(step, &credit.id, credit.member, credit.bytes),
        Message::StartMessage(m) => pass_on(step, &m.id.clone(), RunMessage::StartMessage(m)),
        Message::PredictionMessage(m) => {
            pass_on(step, &m.id.clone(), RunMessage::PredictionMessage(m));
        }
        Message::DroppedMessage(m) => pass_on(step, &m.id.clone(), RunMessage::DroppedMessage(m)),
        Message::UsageMessage(m) => pass_on(step, &m.id.clone(), RunMessage::UsageMessage(m)),
        Message::EndMessage(end) => ended(step, end),
        Message::ErrorMessage(error) => refused(step, error),
        Message::Done(_) | Message::Unknown(_) => {}
    }
}

fn answered(step: &mut Step, id: &str, answer: Value) {
    let pending = &mut step.state.pending;
    let Some(position) = pending.iter().position(|pending| pending.id == id) else {
        return room::accepted(step, id);
    };
    let answered = pending.remove(position);
    if let Command::SetPop(set_pop) = answered.command {
        step.state.pop = Some(set_pop.pop);
        step.state.pop_error = None;
    }
    if answered.origin == Origin::Caller {
        step.emit(Output::Completed {
            command_id: answered.id,
            answer,
        });
    }
}

fn grant(step: &mut Step, id: &str, member: Option<i64>, bytes: i64) {
    let epoch = step.state.epoch;
    let read = step.state.uploads.grant(epoch, id, member, bytes);
    step.outputs.extend(read);
}

fn pass_on(step: &mut Step, id: &str, message: RunMessage) {
    if step.state.source_on_server(id).is_some() {
        step.deliver(id, message);
        room::accepted(step, id);
    }
}

fn ended(step: &mut Step, end: EndMessage) {
    // This answers no send, and a resend would send the source twice.
    if step.state.waiting.holds_back(&end.id) {
        return;
    }
    let Some(source) = step.state.source_on_server(&end.id) else {
        return;
    };
    // A live source that ends this way is a stream that stopped, not a result.
    let stream_stopped = match end.reason {
        EndMessageReason::Eos => Some(RetryingMessageReason::Eos),
        EndMessageReason::Error => Some(RetryingMessageReason::Error),
        EndMessageReason::Preempted | EndMessageReason::Stopped => None,
    };
    if let Some(reason) = stream_stopped
        && source.is_live()
        && !source.is_stopping()
    {
        let cause = RetryCause {
            reason,
            error_code: None,
            message: end.message,
        };
        return sending::schedule_resend(step, &end.id, cause);
    }
    let id = end.id.clone();
    if !source.is_stopping() {
        step.deliver(&id, RunMessage::EndMessage(end));
    }
    end_source(step, &id, None);
}

fn refused(step: &mut Step, message: ErrorMessage) {
    let rejected = Error {
        error_code: Some(message.error),
        ..Error::new(
            ErrorKind::CommandRejected,
            format!("the server refused the command: {}", message.message),
        )
    };
    let Some(id) = message.id else {
        return step.state.diagnostics.failed(rejected);
    };
    let pending = &mut step.state.pending;
    if let Some(position) = pending.iter().position(|pending| pending.id == id) {
        let refused = pending.remove(position);
        return match refused.origin {
            Origin::Reconnect => {
                reconnect::held_pop_failed(step, rejected, SocketFate::ToBeClosed);
            }
            Origin::Caller if refused.sets_pop() => reconnect::set_pop_failed(step, id, rejected),
            Origin::Caller => step.fail_command(id, rejected),
        };
    }
    if step.state.source_on_server(&id).is_some() {
        source_refused(step, &id, rejected, message.message);
    } else {
        step.state.diagnostics.failed(rejected);
    }
}

fn source_refused(step: &mut Step, id: &str, rejected: Error, text: String) {
    let Some(source) = step.state.source(id) else {
        return;
    };
    match rejected.error_code.as_deref() {
        _ if source.is_stopping() => end_source(step, id, None),
        Some("queue_full") if !source.source.options.preempt => room::refused(step, id),
        Some("overloaded") => overloaded(step, id, rejected, text),
        _ => end_source(step, id, Some(rejected)),
    }
}

fn overloaded(step: &mut Step, id: &str, rejected: Error, text: String) {
    // This answers no send, and a resend would send the source twice.
    if step.state.waiting.holds_back(id) {
        return;
    }
    let is_live = step.state.source(id).is_some_and(OpenSource::is_live);
    if !is_live && step.gives_up(step.series_start()) {
        end_source(step, id, Some(rejected));
    } else {
        let cause = RetryCause {
            reason: RetryingMessageReason::Overloaded,
            error_code: rejected.error_code,
            message: Some(text),
        };
        sending::schedule_resend(step, id, cause);
    }
}

fn wait_for_frame(step: &mut Step) {
    if step.state.liveness.waiting_since.is_some() {
        return;
    }
    step.state.liveness.start(step.moment.elapsed);
    // One timer covers a quiet socket and looks again when it runs out, so a frame costs no timer.
    if !step.state.timers.is_armed(&TimerKind::Liveness) {
        let half = step.state.settings.half_liveness_window();
        step.arm(TimerKind::Liveness, half);
    }
}

fn look_for_silence(step: &mut Step) {
    let state = &mut step.state;
    match state.liveness.look(step.moment.elapsed, &state.settings) {
        Look::NobodyWaits => {}
        Look::Quiet { look_again } => step.arm(TimerKind::Liveness, look_again),
        Look::PingNow { look_again } => {
            step.send(&Command::Ping(Ping {
                id: "liveness".to_string(),
                raw: Map::new(),
            }));
            step.arm(TimerKind::Liveness, look_again);
        }
        Look::Silent => reconnect::failed(step, Failure::Silent),
    }
}

fn timer_elapsed(step: &mut Step, id: TimerId) {
    match (step.state.timers.elapse(id), step.state.phase) {
        (Some(TimerKind::Backoff), Phase::BackingOff) => reconnect::connect(step),
        (Some(TimerKind::Liveness), Phase::Open) => look_for_silence(step),
        (Some(TimerKind::Waiting), Phase::Open) => {
            room::end_expired(step);
            room::try_send_head(step);
        }
        (Some(TimerKind::Resend(source)), Phase::Open) => sending::resend(step, &source),
        _ => {}
    }
}
