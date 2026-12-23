use super::fixtures::{self, flag, millis, text};
use super::session::stream_error;
use crate::engine::error::Error;
use crate::engine::frame_codec::{Frame, Malformed};
use crate::engine::io::{
    IdleReason, Input, Moment, Outcome, Output, ReadExtent, Report, SocketFate, TokenUse,
};
use crate::engine::machine::step;
use crate::engine::settings::Settings;
use crate::engine::source::{Media, Member, Source, SourceOptions, Upload, UploadContent};
use crate::engine::state::{Phase, SendState, State, StopCause};
use crate::engine::timers::{TimerId, TimerKind};
use crate::engine::uploads::UploadToken;
use crate::protocol::{GetGraphFormat, Message, Pop};
use serde_json::{Value, json};
use std::collections::HashMap;
use std::time::{Duration, UNIX_EPOCH};

#[test]
fn every_scenario_has_its_stated_outputs_and_state_at_every_step() {
    let scenarios = fixtures::load("scenarios.json");
    fixtures::replay(&scenarios, |scenario| outcome(scenario, &scenarios));
}

fn outcome(scenario: &Value, scenarios: &[Value]) -> Result<(), String> {
    let mut chain = vec![scenario];
    while let Some(after) = chain[0].get("after") {
        let earlier = scenarios.iter().find(|s| s["name"] == *after);
        chain.insert(0, earlier.ok_or(format!("no scenario is named {after}"))?);
        assert!(chain.len() <= scenarios.len(), "after leads back to itself");
    }
    let settings = chain
        .iter()
        .rev()
        .find_map(|s| s.get("settings"))
        .unwrap_or(&Value::Null);
    let mut replay = Replay::new(settings_of(settings));
    for part in chain {
        for (index, written) in part["steps"].as_array().unwrap().iter().enumerate() {
            replay
                .step(written)
                .map_err(|problem| format!("{}, step {}: {problem}", part["name"], index + 1))?;
        }
    }
    Ok(())
}

fn settings_of(written: &Value) -> Settings {
    let defaults = Settings::default();
    let duration = |key: &str, default| millis(&written[key]).unwrap_or(default);
    Settings {
        initial_delay: duration("initialMs", defaults.initial_delay),
        cap_delay: duration("capMs", defaults.cap_delay),
        healthy_duration: duration("healthyMs", defaults.healthy_duration),
        give_up_duration: duration("giveUpMs", defaults.give_up_duration),
        token_margin: duration("refreshMs", defaults.token_margin),
        liveness_window: duration("silentMs", defaults.liveness_window),
        waiting_limit: written["waitingLimit"]
            .as_u64()
            .map_or(defaults.waiting_limit, |n| n as usize),
        wait_bound: duration("waitBoundMs", defaults.wait_bound),
    }
}

struct Replay {
    state: State,
    at: Duration,
    wall_ahead: Duration,
    epoch: u64,
    timer_names: HashMap<TimerId, String>,
    latest_timers: HashMap<String, TimerId>,
    reads: HashMap<String, (u64, UploadToken)>,
}

impl Replay {
    fn new(settings: Settings) -> Replay {
        Replay {
            state: State::new(settings),
            at: Duration::ZERO,
            wall_ahead: Duration::ZERO,
            epoch: 0,
            timer_names: HashMap::new(),
            latest_timers: HashMap::new(),
            reads: HashMap::new(),
        }
    }

    fn step(&mut self, written: &Value) -> Result<(), String> {
        self.at = millis(&written["atMs"]).unwrap_or(self.at);
        self.wall_ahead += millis(&written["wallJumpMs"]).unwrap_or_default();
        let moment = Moment {
            now: UNIX_EPOCH + Duration::from_secs(1_800_000_000) + self.at + self.wall_ahead,
            elapsed: self.at,
            random: written["random"].as_f64().unwrap_or(0.5),
        };
        let input = self.input(&written["in"], moment);
        let (state, outputs) = step(self.state.clone(), input, moment);
        self.state = state;
        self.remember(&outputs);

        let got: Vec<Value> = outputs.iter().map(|output| self.written(output)).collect();
        if !outputs_match(written["out"].as_array().unwrap(), &got) {
            return Err(format!("out is {}, want {}", json!(got), written["out"]));
        }
        let state = self.written_state();
        match written.get("state") {
            Some(want) if !matches(want, &state) => Err(format!("state is {state}, want {want}")),
            _ => Ok(()),
        }
    }

    fn input(&self, written: &Value, moment: Moment) -> Input {
        let report = match text(&written["kind"]).as_str() {
            "setPop" => return Input::SetPop(Pop::from_json(&written["pop"]).unwrap()),
            "setSource" => return Input::SetSource(source(written)),
            "stopSource" => return Input::StopSource(text(&written["id"])),
            "ping" => return Input::Ping,
            "quit" => return Input::Quit,
            "getGraph" => {
                return Input::GetGraph {
                    format: GetGraphFormat::Dot,
                    verbose: None,
                };
            }
            "elapsed" => return Input::Elapsed(self.latest_timers[&text(&written["timer"])]),
            "uploadFailed" => {
                let (epoch, token) = self.reads[&text(&written["id"])];
                let cause = stream_error();
                let report = Report::UploadFailed { token, cause };
                return Input::Reported { epoch, report };
            }
            "message" => Report::Received(Box::new(Message::decode(&written["message"]))),
            "failed" => Report::Failed(fixtures::failure(&written["failure"])),
            "exchanged" => {
                let lifetime = written["expiresInMs"].as_i64().unwrap();
                let length = Duration::from_millis(lifetime.unsigned_abs());
                Report::Exchanged {
                    expires_at: if lifetime < 0 {
                        moment.now - length
                    } else {
                        moment.now + length
                    },
                }
            }
            "opened" => Report::Opened,
            "reading" => Report::Reading,
            "malformed" => Report::Malformed(Malformed("not JSON".to_string())),
            other => panic!("unknown input kind {other}"),
        };
        let epoch = written["epoch"].as_u64().unwrap_or(self.epoch);
        Input::Reported { epoch, report }
    }

    fn remember(&mut self, outputs: &[Output]) {
        for output in outputs {
            match output {
                Output::Connect { epoch, .. } => self.epoch = *epoch,
                Output::ReadUpload(read) => {
                    self.reads
                        .insert(read.run_id.clone(), (read.epoch, read.token));
                }
                Output::StartTimer { id, .. } => {
                    // A timer the same step cancelled is not in the state any more, so no scenario can elapse it.
                    let armed = self
                        .state
                        .timers
                        .armed()
                        .iter()
                        .find(|timer| timer.id == *id);
                    let name = armed.map_or(
                        "a timer cancelled in the step that armed it".to_string(),
                        |timer| timer_name(&timer.kind),
                    );
                    self.timer_names.insert(*id, name.clone());
                    self.latest_timers.insert(name, *id);
                }
                _ => {}
            }
        }
    }

    fn written(&self, output: &Output) -> Value {
        match output {
            Output::Issued(id) => json!({"kind": "issued", "id": id}),
            Output::Send(Frame::Text(text)) => {
                json!({"kind": "send", "command": serde_json::from_str::<Value>(text).unwrap()})
            }
            Output::Send(Frame::Binary(_)) => {
                json!({"kind": "a binary frame, which no scenario can cause"})
            }
            Output::ReadUpload(read) => {
                json!({"kind": "readUpload", "id": read.run_id, "whole": matches!(read.extent, ReadExtent::Whole(_))})
            }
            Output::Deliver { run_id, message } => {
                json!({"kind": "deliver", "run": run_id, "message": message.to_json()})
            }
            Output::CloseRun { run_id, outcome } => {
                let (error, from_caller) = match outcome {
                    Outcome::Ended => (Value::Null, false),
                    Outcome::Failed(error) => (cause(error), false),
                    Outcome::StreamFailed(_) => (Value::Null, true),
                };
                json!({"kind": "closeRun", "run": run_id, "error": error, "fromCaller": from_caller})
            }
            Output::Completed { command_id, .. } => {
                json!({"kind": "completed", "command": command_id})
            }
            Output::CommandFailed { command_id, error } => {
                json!({"kind": "commandFailed", "command": command_id, "error": cause(error)})
            }
            Output::Connect { epoch, token } => {
                json!({"kind": "connect", "epoch": epoch, "exchange": *token == TokenUse::Exchange})
            }
            Output::Accept { epoch } => json!({"kind": "accept", "epoch": epoch}),
            Output::GoIdle { reason, socket } => {
                let cause = match reason {
                    IdleReason::GaveUp(error) => cause(error),
                    IdleReason::ClosedByCaller | IdleReason::IdleSocketClosed => Value::Null,
                };
                json!({"kind": "goIdle", "socketFailed": *socket == SocketFate::AlreadyFailed, "cause": cause})
            }
            Output::CloseSocket => json!({"kind": "closeSocket"}),
            Output::StartTimer { id, delay } => {
                json!({"kind": "startTimer", "timer": self.timer_names[id], "delayMs": delay.as_millis() as u64})
            }
            Output::CancelTimer(id) => {
                json!({"kind": "cancelTimer", "timer": self.timer_names[id]})
            }
        }
    }

    fn written_state(&self) -> Value {
        let state = &self.state;
        let phase = match state.phase {
            Phase::Idle => "idle",
            Phase::Connecting => "connecting",
            Phase::BackingOff => "backingOff",
            Phase::Open => "open",
            Phase::Closed => "closed",
        };
        let sources: Vec<Value> = state
            .sources
            .iter()
            .map(|source| {
                json!({
                    "id": source.id,
                    "cancelled": source.stop == Some(StopCause::Cancelled),
                    "stopping": source.is_stopping(),
                    "awaitingResend": source.send == SendState::AwaitingResend,
                })
            })
            .collect();
        json!({
            "phase": phase,
            "epoch": state.epoch,
            "reconnects": state.diagnostics.reconnects,
            "lastError": state.diagnostics.last_error.as_ref().map(cause),
            "timers": state.timers.armed().iter().map(|timer| timer_name(&timer.kind)).collect::<Vec<_>>(),
            "waiting": state.waiting.waiters.iter().map(|waiter| &waiter.id).collect::<Vec<_>>(),
            "sources": sources,
        })
    }
}

fn source(written: &Value) -> Source {
    let media = match written.get("group") {
        Some(members) => Media::Group(members.as_array().unwrap().iter().map(member).collect()),
        None => match member(written) {
            Member::Url(url) => Media::Url(url),
            Member::Upload(upload) => Media::Upload(upload),
        },
    };
    let options = SourceOptions {
        live: flag(&written["live"]),
        preempt: flag(&written["preempt"]),
        ..SourceOptions::default()
    };
    Source { media, options }
}

fn member(written: &Value) -> Member {
    match written.get("upload") {
        Some(upload) => Member::Upload(Upload {
            content_type: text(&upload["contentType"]),
            content: UploadContent::Stream {
                length: upload["length"].as_u64(),
            },
        }),
        None => {
            let url = written["url"].as_str();
            Member::Url(url.unwrap_or("https://example.com/a.jpg").to_string())
        }
    }
}

fn timer_name(kind: &TimerKind) -> String {
    match kind {
        TimerKind::Backoff => "backoff".to_string(),
        TimerKind::Liveness => "liveness".to_string(),
        TimerKind::Waiting => "waiting".to_string(),
        TimerKind::Resend(id) => format!("resend:{id}"),
    }
}

fn cause(error: &Error) -> Value {
    error.cause().to_json()
}

/// Whether the written items and the outputs pair up one to one. The sends and the items marked ordered take outputs in the order
/// written.
fn outputs_match(want: &[Value], got: &[Value]) -> bool {
    want.len() == got.len() && assign(want, got, &mut vec![false; got.len()], 0)
}

// Backtracks, so an item that fits several outputs cannot take the only one another item fits.
fn assign(want: &[Value], got: &[Value], used: &mut [bool], after_last_ordered: usize) -> bool {
    let Some((item, rest)) = want.split_first() else {
        return true;
    };
    let ordered = item["kind"] == "send" || flag(&item["ordered"]);
    let first = if ordered { after_last_ordered } else { 0 };
    (first..got.len()).any(|index| {
        if used[index] || !item_matches(item, &got[index]) {
            return false;
        }
        used[index] = true;
        let next_ordered = if ordered {
            index + 1
        } else {
            after_last_ordered
        };
        let assigned = assign(rest, got, used, next_ordered);
        used[index] = assigned;
        assigned
    })
}

fn item_matches(item: &Value, output: &Value) -> bool {
    let mut keys = item.as_object().unwrap().clone();
    keys.remove("ordered");
    matches(&Value::Object(keys), output)
}

/// Only what is written is compared: an object by its written keys, where null is null or absent; an array element by element.
fn matches(want: &Value, got: &Value) -> bool {
    match (want, got) {
        (Value::Object(want), Value::Object(got)) => want
            .iter()
            .all(|(key, value)| matches(value, got.get(key).unwrap_or(&Value::Null))),
        (Value::Array(want), Value::Array(got)) => {
            want.len() == got.len() && want.iter().zip(got).all(|(want, got)| matches(want, got))
        }
        _ => want == got,
    }
}

#[test]
fn the_matcher_accepts_and_refuses_what_its_rules_say() {
    for (rule, want, got, matched) in [
        (
            "an item that fits two outputs leaves the one a stricter item needs",
            json!([{"kind": "closeRun"}, {"kind": "closeRun", "run": "1"}]),
            json!([{"kind": "closeRun", "run": "1"}, {"kind": "closeRun", "run": "2"}]),
            true,
        ),
        (
            "ordered items match only in the order written",
            json!([{"kind": "closeSocket", "ordered": true}, {"kind": "connect", "ordered": true}]),
            json!([{"kind": "connect"}, {"kind": "closeSocket"}]),
            false,
        ),
        (
            "a key written as null matches an absent one",
            json!([{"cause": null}]),
            json!([{}]),
            true,
        ),
        (
            "a key written as null does not match a value",
            json!([{"cause": null}]),
            json!([{"cause": "x"}]),
            false,
        ),
    ] {
        let want = want.as_array().unwrap();
        let got = got.as_array().unwrap();

        assert_eq!(outputs_match(want, got), matched, "{rule}");
    }
}
