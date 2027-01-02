use serde_json::{Map, Value};

use crate::photo_answer::with_objects;
use crate::protocol::{EndMessageReason, Message};
use crate::run_event::{RunEnd, RunEndReason, Status};
use crate::server_message::ServerMessage;
use crate::{RunEvent, Source, StatusState};

#[derive(Debug, Clone)]
pub(crate) struct Playback {
    units_before: i64,
    units_now: i64,
    frames_dropped_before: Option<i64>,
    frames_dropped_now: Option<i64>,
    media_id: Option<String>,
    reason: RunEndReason,
}

pub(crate) struct Step {
    pub(crate) playback: Playback,
    pub(crate) event: Option<RunEvent>,
}

impl Playback {
    pub(crate) fn new() -> Self {
        Self {
            units_before: 0,
            units_now: 0,
            frames_dropped_before: None,
            frames_dropped_now: None,
            media_id: None,
            reason: RunEndReason::Stopped,
        }
    }
}

pub(crate) fn on_message(playback: Playback, received: ServerMessage, source: &Source) -> Step {
    let ServerMessage {
        message,
        prediction_json,
    } = received;
    match message {
        Message::Usage {
            milli_compute_units,
            ..
        } => quiet(counted(playback, milli_compute_units)),
        Message::End {
            milli_compute_units,
            dropped_frames,
            reason,
            ..
        } => {
            let counted = counted(playback, milli_compute_units);
            let reason = match reason {
                EndMessageReason::Eos => RunEndReason::Eos,
                EndMessageReason::Preempted => RunEndReason::Preempted,
                EndMessageReason::Stopped | EndMessageReason::Error => counted.reason,
            };
            let frames_dropped_now = dropped_frames.or(counted.frames_dropped_now);
            quiet(Playback {
                reason,
                frames_dropped_now,
                ..counted
            })
        }
        Message::Prediction { prediction, .. } => {
            let result = crate::Result {
                source: source.clone(),
                predictions: vec![with_objects(prediction)],
                predictions_json: prediction_json.into_iter().collect(),
                compute_units: compute_units_of(&playback),
                media_id: playback.media_id.clone(),
                error: None,
            };
            let event = Some(RunEvent::Result(result));
            Step { playback, event }
        }
        Message::Start { ref media_id, .. } => {
            let recording = status_of(&message);
            let playback = Playback {
                media_id: media_id.clone(),
                ..playback
            };
            told(playback, recording)
        }
        Message::Warning { .. } => {
            let warning = status_of(&message);
            let frames_dropped_now = warning
                .as_ref()
                .and_then(|status| status.info.as_ref())
                .and_then(frames_dropped_in)
                .or(playback.frames_dropped_now);
            let playback = Playback {
                frames_dropped_now,
                ..playback
            };
            told(playback, warning)
        }
        Message::Status { .. } | Message::Dropped { .. } => {
            let status = status_of(&message);
            told(playback, status)
        }
        Message::Credit { .. }
        | Message::Done
        | Message::Error { .. }
        | Message::Pong { .. }
        | Message::PurpleResult { .. }
        | Message::Send { .. } => quiet(playback),
    }
}

/// What a message tells the app about a wait or a warning.
pub(crate) fn status_of(message: &Message) -> Option<Status> {
    match message {
        Message::Start { media_id, .. } => {
            let recording = media_id.as_ref().filter(|id| !id.is_empty());
            recording.map(|id| Status {
                media_id: Some(id.clone()),
                ..Status::of(StatusState::Recording)
            })
        }
        Message::Status {
            state,
            message,
            ability,
            ..
        } => Some(Status {
            message: message.clone(),
            ability: ability.clone(),
            ..Status::of(StatusState::from(state.as_str()))
        }),
        Message::Warning { info, message, .. } => {
            let info: Option<Map<String, Value>> = info.clone().map(|info| {
                info.into_iter()
                    .map(|(name, value)| (name, value.unwrap_or_default()))
                    .collect()
            });
            Some(Status {
                message: message.clone(),
                info,
                ..Status::of(StatusState::Warning)
            })
        }
        Message::Dropped { count, .. } => Some(Status {
            count: Some(count.unwrap_or_default()),
            ..Status::of(StatusState::Dropped)
        }),
        _ => None,
    }
}

/// A new connection counts compute units and dropped frames from zero.
pub(crate) fn on_drop(playback: Playback) -> Playback {
    Playback {
        units_before: playback.units_before + playback.units_now,
        units_now: 0,
        frames_dropped_before: dropped_frames_of(&playback),
        frames_dropped_now: None,
        ..playback
    }
}

pub(crate) fn end_of(playback: &Playback) -> RunEnd {
    RunEnd {
        compute_units: compute_units_of(playback),
        reason: playback.reason,
        dropped_frames: dropped_frames_of(playback),
    }
}

fn quiet(playback: Playback) -> Step {
    told(playback, None)
}

fn told(playback: Playback, status: Option<Status>) -> Step {
    let event = status.map(RunEvent::Status);
    Step { playback, event }
}

fn counted(playback: Playback, milli_compute_units: Option<i64>) -> Playback {
    Playback {
        units_now: milli_compute_units.unwrap_or(playback.units_now),
        ..playback
    }
}

fn compute_units_of(playback: &Playback) -> f64 {
    (playback.units_before + playback.units_now) as f64 / 1000.0
}

fn dropped_frames_of(playback: &Playback) -> Option<i64> {
    let reported = [playback.frames_dropped_before, playback.frames_dropped_now];
    reported
        .into_iter()
        .flatten()
        .reduce(|sum, count| sum + count)
}

fn frames_dropped_in(info: &Map<String, Value>) -> Option<i64> {
    let code = info.get("code")?.as_str()?;
    let total = info.get("total")?.as_i64();
    total.filter(|_| code == "frames_dropped")
}

#[cfg(test)]
mod tests {
    use serde_json::{Value, json};

    use super::{Playback, end_of, on_drop, on_message};
    use crate::server_message::server_message_of;
    use crate::{Media, RunEndReason, RunEvent, Source, StatusState};

    fn played(messages: impl IntoIterator<Item = Value>) -> (Playback, Vec<RunEvent>) {
        let media = Media::url("rtsp://front-door");
        let source = Source::Media(Box::new(media));
        let mut playback = Playback::new();
        let mut events = Vec::new();
        for mut message in messages {
            message["id"] = "source-1".into();
            let text = message.to_string();
            let received = server_message_of(&text).unwrap().unwrap();
            let step = on_message(playback, received, &source);
            playback = step.playback;
            events.extend(step.event);
        }
        (playback, events)
    }

    #[test]
    fn a_result_carries_the_compute_units_so_far() {
        let usage = json!({ "type": "usage", "milliComputeUnits": 1500 });
        let prediction = json!({ "type": "prediction", "prediction": {} });

        let (_, events) = played([usage, prediction]);

        let compute_units = match &events[..] {
            [RunEvent::Result(result)] => Some(result.compute_units),
            _ => None,
        };
        assert_eq!(compute_units, Some(1.5));
    }

    #[test]
    fn a_preempted_source_ends_the_run_as_preempted() {
        let end = json!({ "type": "end", "reason": "preempted", "milliComputeUnits": 250 });

        let (playback, _) = played([end]);

        let run_end = end_of(&playback);
        assert_eq!(run_end.reason, RunEndReason::Preempted);
        assert_eq!(run_end.compute_units, 0.25);
    }

    #[test]
    fn a_recording_source_gives_its_media_id_on_the_status_and_each_result() {
        let start = json!({ "type": "start", "mediaId": "recording-1" });
        let prediction = json!({ "type": "prediction", "prediction": {} });

        let (_, events) = played([start, prediction]);

        let recording = Some("recording-1".to_owned());
        let media_ids: Vec<_> = events
            .iter()
            .map(|event| match event {
                RunEvent::Status(status) if status.state == StatusState::Recording => {
                    status.media_id.clone()
                }
                RunEvent::Result(result) => result.media_id.clone(),
                _ => None,
            })
            .collect();
        assert_eq!(media_ids, [recording.clone(), recording]);
    }

    #[test]
    fn a_warning_of_dropped_frames_counts_them_for_the_end() {
        let info = json!({ "code": "frames_dropped", "total": 7 });
        let warning = json!({ "type": "warning", "info": info });

        let (playback, _) = played([warning]);

        assert_eq!(end_of(&playback).dropped_frames, Some(7));
    }

    #[test]
    fn the_end_of_a_livestream_has_the_frames_skipped_on_every_connection() {
        let info = json!({ "code": "frames_dropped", "total": 7 });
        let warning = json!({ "type": "warning", "info": info });
        let end = json!({ "type": "end", "reason": "eos", "droppedFrames": 5 });
        let (first_connection, _) = played([warning]);
        let reconnected = on_drop(first_connection);
        let text = {
            let mut end = end;
            end["id"] = "source-1".into();
            end.to_string()
        };
        let received = server_message_of(&text).unwrap().unwrap();
        let source = Source::Media(Box::new(Media::url("rtsp://front-door")));

        let step = on_message(reconnected, received, &source);

        assert_eq!(end_of(&step.playback).dropped_frames, Some(12));
    }

    #[test]
    fn dropped_predictions_are_reported_with_their_count() {
        let dropped = json!({ "type": "dropped", "count": 3 });

        let (_, events) = played([dropped]);

        let count = match &events[..] {
            [RunEvent::Status(status)] if status.state == StatusState::Dropped => status.count,
            _ => None,
        };
        assert_eq!(count, Some(3));
    }
}
