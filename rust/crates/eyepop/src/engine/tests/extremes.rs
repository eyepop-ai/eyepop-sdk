use super::session::{live, preempting, received, stream, stream_error, upload_source, url};
use crate::engine::backoff;
use crate::engine::io::{Input, Moment, Output, Report, StreamPosition};
use crate::engine::machine::step;
use crate::engine::settings::Settings;
use crate::engine::state::State;
use crate::engine::supervision::Failure;
use crate::engine::timers::TimerKind;
use serde_json::json;
use std::time::{Duration, UNIX_EPOCH};

#[test]
fn a_random_value_that_is_not_a_number_is_no_delay() {
    assert_eq!(
        backoff::delay(3, f64::NAN, &Settings::default()),
        Duration::ZERO
    );
}

#[test]
fn the_longest_delays_saturate() {
    let settings = Settings {
        initial_delay: Duration::MAX,
        cap_delay: Duration::MAX,
        ..Settings::default()
    };

    assert_eq!(backoff::delay(u32::MAX, 1.0, &settings), Duration::MAX);
}

/// Feeds every kind of input, the timers and reads the core asks for included.
fn run_through(settings: Settings, moments: [Moment; 2]) {
    let mut state = State::new(settings);
    let mut token = None;
    let mut feed = |input: Input, moment: Moment| {
        let (next, outputs) = step(state.clone(), input, moment);
        for output in &outputs {
            if let Output::ReadUpload(read) = output {
                token = Some(read.token);
            }
        }
        state = next;
        (state.clone(), token)
    };
    let [first, then] = moments;
    let report = |epoch, report| Input::Reported { epoch, report };

    feed(Input::SetSource(live(url())), first);
    feed(
        report(
            1,
            Report::Exchanged {
                expires_at: first.now,
            },
        ),
        then,
    );
    feed(report(1, Report::Opened), first);
    feed(report(1, Report::Reading), first);
    feed(
        Input::SetSource(upload_source(stream(Some(u64::MAX)))),
        then,
    );
    let grant = json!({"type": "send", "id": "2", "credit": i64::MAX});
    feed(report(1, received(grant.clone())), then);
    let (_, token) = feed(report(1, received(grant)), then);
    let token = token.unwrap();
    let data = vec![0; 100];
    let stream = StreamPosition::MoreToRead;
    feed(
        report(
            1,
            Report::UploadRead {
                token,
                data,
                stream,
            },
        ),
        then,
    );
    feed(Input::SetSource(url()), then);
    let full = json!({"type": "error", "id": "3", "error": "queue_full", "message": "full"});
    feed(report(1, received(full)), then);
    feed(Input::SetSource(preempting(url())), first);
    let busy = json!({"type": "error", "id": "1", "error": "overloaded", "message": "busy"});
    feed(report(1, received(busy)), then);
    let cause = stream_error();
    let (state, _) = feed(report(1, Report::UploadFailed { token, cause }), first);
    for timer in state.timers.armed() {
        feed(Input::Elapsed(timer.id), then);
    }
    let refused = Failure::Upgrade {
        status: Some(503),
        retry_after: Some(Duration::MAX),
    };
    for _ in 0..3 {
        let (state, _) = feed(Input::Ping, first);
        let (state, _) = feed(report(state.epoch, Report::Failed(refused.clone())), then);
        let backoff = state
            .timers
            .armed()
            .iter()
            .find(|timer| timer.kind == TimerKind::Backoff);
        if let Some(backoff) = backoff {
            feed(Input::Elapsed(backoff.id), first);
        }
    }
    feed(Input::Quit, then);
}

#[test]
fn no_clock_random_value_or_setting_makes_a_step_panic() {
    let moment = |seconds, random| Moment {
        now: UNIX_EPOCH
            + Duration::from_secs(if seconds == u64::MAX {
                1 << 60
            } else {
                seconds
            }),
        elapsed: Duration::from_secs(seconds),
        random,
    };
    let all = |duration, waiting_limit| Settings {
        initial_delay: duration,
        cap_delay: duration,
        healthy_duration: duration,
        give_up_duration: duration,
        waiting_limit,
        wait_bound: duration,
        token_margin: duration,
        liveness_window: duration,
    };
    for settings in [
        Settings::default(),
        all(Duration::ZERO, 0),
        all(Duration::MAX, usize::MAX),
    ] {
        for random in [0.0, 1.0, f64::NAN, f64::INFINITY, f64::NEG_INFINITY] {
            let (start, end) = (moment(0, random), moment(u64::MAX, random));
            run_through(settings.clone(), [start, end]);
            run_through(settings.clone(), [end, start]);
        }
    }
}
