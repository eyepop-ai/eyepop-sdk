use super::error::Error;
use super::frame_codec;
use super::io::{Moment, Output};
use super::state::{Phase, State};
use super::timers::TimerKind;
use crate::protocol::{Command, RunMessage};
use std::time::Duration;

/// One step in progress: the state it changes and the outputs so far, in order.
pub(super) struct Step {
    pub state: State,
    pub outputs: Vec<Output>,
    pub moment: Moment,
    /// A source that held a slot on the server ended in this step.
    pub slot_freed: bool,
}

impl Step {
    pub fn new(state: State, moment: Moment) -> Step {
        Step {
            state,
            outputs: Vec::new(),
            moment,
            slot_freed: false,
        }
    }

    pub fn now(&self) -> Duration {
        self.moment.elapsed
    }

    pub fn emit(&mut self, output: Output) {
        self.outputs.push(output);
    }

    pub fn send(&mut self, command: &Command) {
        self.emit(Output::Send(frame_codec::encode(command)));
    }

    pub fn deliver(&mut self, run_id: &str, message: RunMessage) {
        self.emit(Output::Deliver {
            run_id: run_id.to_string(),
            message: Box::new(message),
        });
    }

    pub fn fail_command(&mut self, command_id: String, error: Error) {
        self.state.diagnostics.failed(error.clone());
        self.emit(Output::CommandFailed { command_id, error });
    }

    pub fn arm(&mut self, kind: TimerKind, delay: Duration) {
        let start = self.state.timers.arm(kind, delay);
        self.emit(start);
    }

    pub fn cancel(&mut self, kind: &TimerKind) {
        self.outputs.extend(self.state.timers.cancel(kind));
    }

    pub fn cancel_all_timers(&mut self) {
        self.outputs.extend(self.state.timers.cancel_all());
    }

    /// The attempt a failure now counts as: 0 once the socket was healthy for long enough.
    pub fn attempt(&self) -> u32 {
        let series = &self.state.series;
        if self.state.phase == Phase::Open {
            series.attempt_when_open(self.now(), self.state.settings.healthy_duration)
        } else {
            series.attempt
        }
    }

    pub fn series_start(&self) -> Duration {
        if self.state.phase == Phase::Open && self.attempt() == 0 {
            return self.now();
        }
        self.state.series.reconnecting_since.unwrap_or(self.now())
    }

    pub fn gives_up(&self, series_start: Duration) -> bool {
        self.now().saturating_sub(series_start) >= self.state.settings.give_up_duration
    }
}
