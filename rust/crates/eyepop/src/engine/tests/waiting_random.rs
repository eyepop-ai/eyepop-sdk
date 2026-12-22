//! Random events through the core, which must never strand the waiting list, reorder it or send a source twice.

use super::session::{
    bytes, closed, empty_pop, live, preempting, read_answer, read_failure, received, stream,
    stream_error, upload_source, url,
};
use crate::engine::frame_codec::Frame;
use crate::engine::io::{Input, Moment, Output, ReadExtent, ReadUpload, Report, StreamPosition};
use crate::engine::machine::step;
use crate::engine::settings::Settings;
use crate::engine::state::{Phase, SendState, State};
use crate::engine::timers::TimerKind;
use crate::protocol::RunMessage;
use serde_json::{Value, json};
use std::collections::{BTreeSet, HashMap, HashSet};
use std::time::{Duration, UNIX_EPOCH};

const STEPS: usize = 150;
const SEEDS: u64 = 2000;

type Rule = fn(&Run) -> Result<(), String>;

#[derive(Clone, Copy, PartialEq)]
enum Server {
    /// Answers only a `setSource` that is out, and ends only a source it accepted or one that waits.
    Lawful,
    /// Also gives answers a server never gives: ones it gave before, and `overloaded` for a waiter that is not being sent.
    RepeatsAnswers,
}

/// SplitMix64, so a seed gives the same run on every machine.
struct Random(u64);

impl Random {
    fn next(&mut self) -> u64 {
        self.0 = self.0.wrapping_add(0x9E37_79B9_7F4A_7C15);
        let mut z = self.0;
        z = (z ^ (z >> 30)).wrapping_mul(0xBF58_476D_1CE4_E5B9);
        z = (z ^ (z >> 27)).wrapping_mul(0x94D0_49BB_1331_11EB);
        z ^ (z >> 31)
    }

    fn below(&mut self, limit: usize) -> usize {
        (self.next() % limit as u64) as usize
    }

    fn one_in(&mut self, chances: usize) -> bool {
        self.below(chances) == 0
    }

    fn pick<T: Clone>(&mut self, items: impl IntoIterator<Item = T>) -> Option<T> {
        let items: Vec<T> = items.into_iter().collect();
        (!items.is_empty()).then(|| items[self.below(items.len())].clone())
    }
}

struct Run {
    server: Server,
    random: Random,
    state: State,
    elapsed: Duration,
    log: Vec<String>,
    join_order: HashMap<String, usize>,
    /// The socket these are about.
    epoch: u64,
    unanswered: BTreeSet<String>,
    accepted: BTreeSet<String>,
    answers: Vec<Value>,
    reads: Vec<ReadUpload>,
    sent_twice: Option<String>,
}

impl Run {
    fn new(seed: u64, server: Server) -> Run {
        let settings = Settings {
            waiting_limit: 4,
            wait_bound: Duration::from_secs(90),
            ..Settings::default()
        };
        Run {
            server,
            random: Random(seed),
            state: State::new(settings),
            elapsed: Duration::ZERO,
            log: Vec::new(),
            join_order: HashMap::new(),
            epoch: 0,
            unanswered: BTreeSet::new(),
            accepted: BTreeSet::new(),
            answers: Vec::new(),
            reads: Vec::new(),
            sent_twice: None,
        }
    }

    fn go(mut self, rule: Rule) -> Result<(), String> {
        let expires_at = UNIX_EPOCH + Duration::from_hours(24);
        self.feed(Input::SetPop(empty_pop()));
        self.feed(self.reported(Report::Exchanged { expires_at }));
        self.feed(self.reported(Report::Opened));
        for _ in 0..STEPS {
            let input = self.next_input();
            self.feed(input);
            rule(&self).map_err(|problem| format!("{problem}\n{}", self.log.join("\n")))?;
        }
        Ok(())
    }

    fn reported(&self, report: Report) -> Input {
        let epoch = self.state.epoch;
        Input::Reported { epoch, report }
    }

    fn feed(&mut self, input: Input) {
        self.elapsed += Duration::from_millis(self.random.below(20_000) as u64);
        self.log.push(format!("{:?} {input:?}", self.elapsed));
        let moment = Moment {
            now: UNIX_EPOCH + self.elapsed,
            elapsed: self.elapsed,
            random: self.random.below(9) as f64 / 8.0,
        };
        let answer = match &input {
            Input::Reported {
                report: Report::Received(message),
                ..
            } => Some(message.to_json()),
            _ => None,
        };
        let state = std::mem::replace(&mut self.state, State::new(Settings::default()));
        let (state, outputs) = step(state, input, moment);
        self.state = state;
        if self.state.epoch != self.epoch {
            self.epoch = self.state.epoch;
            self.unanswered.clear();
            self.accepted.clear();
            self.answers.clear();
        }
        if let Some(answer) = answer {
            self.note_answer(answer);
        }
        for output in outputs {
            self.note_output(output);
        }
        let uploads = &self.state.uploads;
        self.reads
            .retain(|read| uploads.run_of(read.token).is_some());
    }

    fn note_answer(&mut self, answer: Value) {
        let Some(id) = answer["id"].as_str().map(str::to_string) else {
            return;
        };
        match answer["type"].as_str() {
            Some("result") => {
                self.unanswered.remove(&id);
                self.accepted.insert(id);
                self.answers.push(answer);
            }
            Some("error") => {
                self.unanswered.remove(&id);
                self.answers.push(answer);
            }
            Some("end") => {
                self.unanswered.remove(&id);
                self.accepted.remove(&id);
            }
            _ => {}
        }
    }

    fn note_output(&mut self, output: Output) {
        match output {
            Output::Deliver { run_id, message }
                if matches!(*message, RunMessage::QueuedMessage(_)) =>
            {
                self.join_order.insert(run_id, self.log.len());
            }
            Output::ReadUpload(read) => self.reads.push(read),
            Output::Send(frame) => {
                if let Some(id) = set_source_id(&frame) {
                    self.log.push(format!("  sent setSource {id}"));
                    if !self.unanswered.insert(id.clone()) {
                        self.sent_twice = Some(id);
                    }
                }
            }
            _ => {}
        }
    }

    /// Whether its `setSource` is out, or its bytes are being read to go with it.
    fn is_being_sent(&self, id: &str) -> bool {
        let is_read =
            |read: &ReadUpload| read.run_id == id && matches!(read.extent, ReadExtent::Whole(_));
        self.unanswered.contains(id) || self.reads.iter().any(is_read)
    }

    fn next_input(&mut self) -> Input {
        if self.state.phase != Phase::Open && self.random.below(10) < 7 {
            return self.progress();
        }
        if self.server == Server::RepeatsAnswers
            && let Some(answer) = self.unlawful_answer()
        {
            return self.reported(received(answer));
        }
        let choice = self.random.below(21);
        self.choose(choice).unwrap_or_else(|| {
            match self.random.pick(self.state.timers.armed().to_vec()) {
                Some(timer) => Input::Elapsed(timer.id),
                None => self.reported(Report::Failed(closed(1001, None))),
            }
        })
    }

    fn progress(&self) -> Input {
        let backoff = self
            .state
            .timers
            .armed()
            .iter()
            .find(|timer| timer.kind == TimerKind::Backoff);
        match (self.state.phase, backoff) {
            (Phase::BackingOff, Some(backoff)) => Input::Elapsed(backoff.id),
            (Phase::Connecting, _) => self.reported(Report::Opened),
            _ => Input::SetSource(url()),
        }
    }

    fn unlawful_answer(&mut self) -> Option<Value> {
        if self.random.one_in(4) {
            return self.random.pick(self.answers.clone());
        }
        if self.random.one_in(6) {
            let waiter = self.random.pick(self.state.waiting.waiters.clone())?;
            return Some(refusal(&waiter.id, "overloaded"));
        }
        None
    }

    fn choose(&mut self, choice: usize) -> Option<Input> {
        let answer = match choice {
            0..=2 => {
                let source = if self.random.one_in(5) {
                    live(url())
                } else {
                    url()
                };
                return Some(Input::SetSource(source));
            }
            3 => {
                return Some(Input::SetSource(upload_source(bytes(
                    self.random.below(99) + 1,
                ))));
            }
            4 => return Some(Input::SetSource(upload_source(stream(Some(10))))),
            5 => return Some(Input::SetSource(upload_source(stream(None)))),
            6..=8 => {
                let state = &self.state;
                let preempts =
                    |id: &String| state.source(id).is_some_and(|s| s.source.options.preempt);
                let refusable: Vec<String> = self
                    .unanswered
                    .iter()
                    .filter(|id| !preempts(id))
                    .cloned()
                    .collect();
                refusal(&self.random.pick(refusable)?, "queue_full")
            }
            9 | 10 => json!({"type": "result", "id": self.random.pick(&self.unanswered)?}),
            11 => refusal(self.random.pick(&self.unanswered)?, "overloaded"),
            12 => refusal(self.random.pick(&self.unanswered)?, "invalid_request"),
            13 => {
                return Some(Input::StopSource(
                    self.random.pick(self.state.source_ids())?,
                ));
            }
            14 => {
                let reason = if self.random.one_in(2) {
                    "eos"
                } else {
                    "stopped"
                };
                let waiting = self.state.waiting.waiters.iter().map(|waiter| &waiter.id);
                let id = self.random.pick(self.accepted.iter().chain(waiting))?;
                json!({"type": "end", "id": id, "reason": reason})
            }
            15 => return Some(self.reported(Report::Failed(closed(1001, None)))),
            16 => return Some(Input::SetSource(preempting(url()))),
            17 => return self.answer_a_read(),
            18 => json!({"type": "credit", "id": self.random.pick(&self.accepted)?, "bytes": 64}),
            _ => return None,
        };
        Some(self.reported(received(answer)))
    }

    fn answer_a_read(&mut self) -> Option<Input> {
        if self.reads.is_empty() {
            return None;
        }
        let read = self.reads.remove(self.random.below(self.reads.len()));
        if self.random.one_in(5) {
            return Some(read_failure(&read, &stream_error()));
        }
        let (ReadExtent::Whole(count) | ReadExtent::UpTo(count)) = read.extent;
        let position = if self.random.one_in(3) {
            StreamPosition::AtEnd
        } else {
            StreamPosition::MoreToRead
        };
        Some(read_answer(
            &read,
            vec![0; count.min(10) as usize],
            position,
        ))
    }
}

fn refusal(id: &str, code: &str) -> Value {
    json!({"type": "error", "id": id, "error": code, "message": "no"})
}

fn set_source_id(frame: &Frame) -> Option<String> {
    let command: Value = match frame {
        Frame::Text(text) => serde_json::from_str(text).unwrap(),
        Frame::Binary(frame) => {
            let (length, rest) = frame.strip_prefix(&[0x02])?.split_first_chunk::<4>()?;
            serde_json::from_slice(&rest[..u32::from_be_bytes(*length) as usize]).unwrap()
        }
    };
    (command["type"] == "setSource").then(|| command["id"].as_str().unwrap().to_string())
}

fn never_stranded(run: &Run) -> Result<(), String> {
    let state = &run.state;
    let waiting = &state.waiting;
    let ids: HashSet<&String> = waiting.waiters.iter().map(|waiter| &waiter.id).collect();
    if ids.len() != waiting.len() {
        return Err("a source waits twice".to_string());
    }
    for id in ids {
        match state.source(id) {
            None => return Err(format!("{id} waits but is not open")),
            Some(source) if source.send == SendState::SentAgain => {
                return Err(format!(
                    "{id} waits and is marked as sent again, so the head would wait for itself"
                ));
            }
            Some(_) => {}
        }
    }
    let will_move = match &waiting.probe {
        Some(probe) if !waiting.contains(probe) => {
            return Err(format!("the probe {probe} does not wait"));
        }
        Some(probe) => {
            run.is_being_sent(probe) || state.timers.is_armed(&TimerKind::Resend(probe.clone()))
        }
        None => {
            let answer_due = |id: &str| run.is_being_sent(id);
            state.timers.is_armed(&TimerKind::Waiting)
                || state
                    .sources
                    .iter()
                    .any(|s| s.send == SendState::SentAgain && answer_due(&s.id))
        }
    };
    if state.phase == Phase::Open && !waiting.is_empty() && !will_move {
        return Err(format!("nothing will send the head of {waiting:?}"));
    }
    Ok(())
}

fn first_in_first_out(run: &Run) -> Result<(), String> {
    let never_accepted = |id: &str| run.state.source(id).is_some_and(|source| !source.accepted);
    let order: Vec<usize> = run
        .state
        .waiting
        .waiters
        .iter()
        .filter(|waiter| never_accepted(&waiter.id))
        .map(|waiter| run.join_order[&waiter.id])
        .collect();
    if order.is_sorted() {
        Ok(())
    } else {
        Err(format!("out of order: {:?}", run.state.waiting))
    }
}

fn no_source_sent_twice(run: &Run) -> Result<(), String> {
    match &run.sent_twice {
        Some(id) => Err(format!(
            "setSource {id} went out twice on one socket with no answer between"
        )),
        None => Ok(()),
    }
}

fn assert_holds(rule: Rule, server: Server, seeds: u64) {
    for seed in 1..=seeds {
        if let Err(problem) = Run::new(seed, server).go(rule) {
            panic!("seed {seed}: {problem}");
        }
    }
}

#[test]
fn the_waiting_list_is_never_stranded() {
    assert_holds(never_stranded, Server::Lawful, SEEDS);
}

#[test]
fn sources_the_server_never_accepted_keep_the_order_they_joined_in() {
    assert_holds(first_in_first_out, Server::Lawful, SEEDS);
}

#[test]
fn no_source_is_sent_twice_on_a_socket() {
    assert_holds(no_source_sent_twice, Server::Lawful, SEEDS);
}

#[test]
fn no_source_is_sent_twice_on_a_socket_by_answers_the_server_repeats() {
    assert_holds(no_source_sent_twice, Server::RepeatsAnswers, SEEDS / 4);
}
