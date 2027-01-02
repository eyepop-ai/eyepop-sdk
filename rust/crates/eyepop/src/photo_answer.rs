use serde::Deserialize;
use serde_json::Value;

use crate::http::not_understood;
use crate::protocol::{EndMessageReason, Message, Prediction};
use crate::server_message::ServerMessage;
use crate::{Error, ErrorCode, Source};

/// What EyePop said about a photo: the whole of a plain request's answer, or collected from the
/// messages of a socket.
#[derive(Deserialize, Default, Clone)]
#[serde(rename_all = "camelCase")]
pub(crate) struct PhotoAnswer {
    predictions: Vec<Value>,
    #[serde(default)]
    milli_compute_units: f64,
    #[serde(skip)]
    media_id: Option<String>,
    #[serde(skip)]
    ended_early: bool,
    #[serde(skip)]
    is_answered: bool,
}

impl PhotoAnswer {
    pub(crate) fn is_answered(&self) -> bool {
        self.is_answered
    }

    pub(crate) fn failed_result(self, source: Source, failure: Error) -> crate::Result {
        let compute_units = self.milli_compute_units / 1000.0;
        failed_result(source, compute_units, self.media_id, failure)
    }
}

pub(crate) fn collect(answer: &mut PhotoAnswer, received: ServerMessage) {
    answer.is_answered = true;
    let counted = |units: i64| units as f64;
    match received.message {
        Message::Prediction { .. } => answer.predictions.extend(received.prediction_json),
        Message::Start { media_id, .. } => answer.media_id = media_id,
        Message::Usage {
            milli_compute_units,
            ..
        } => {
            let latest = milli_compute_units.map(counted);
            answer.milli_compute_units = latest.unwrap_or(answer.milli_compute_units);
        }
        Message::End {
            milli_compute_units,
            reason,
            ..
        } => {
            let total = milli_compute_units.map(counted);
            answer.milli_compute_units = total.unwrap_or(answer.milli_compute_units);
            answer.ended_early = matches!(
                reason,
                EndMessageReason::Preempted | EndMessageReason::Stopped
            );
        }
        _ => {}
    }
}

/// The result of an item of a list that failed.
pub(crate) fn failed_result(
    source: Source,
    compute_units: f64,
    media_id: Option<String>,
    failure: Error,
) -> crate::Result {
    crate::Result {
        source,
        predictions: Vec::new(),
        predictions_json: Vec::new(),
        compute_units,
        media_id: recording_of(media_id),
        error: Some(failure),
    }
}

pub(crate) fn result_of(source: Source, answer: PhotoAnswer) -> Result<crate::Result, Error> {
    if answer.ended_early {
        return Err(Error::own(ErrorCode::Stopped));
    }
    let typed_predictions = answer.predictions.iter().map(prediction_of);
    let predictions = typed_predictions.collect::<Result<_, _>>()?;
    Ok(crate::Result {
        source,
        predictions,
        predictions_json: answer.predictions,
        compute_units: answer.milli_compute_units / 1000.0,
        media_id: recording_of(answer.media_id),
        error: None,
    })
}

fn recording_of(media_id: Option<String>) -> Option<String> {
    media_id.filter(|id| !id.is_empty())
}

fn prediction_of(json: &Value) -> Result<Prediction, Error> {
    let prediction = Prediction::deserialize(json).map_err(not_understood)?;
    Ok(with_objects(prediction))
}

pub(crate) fn with_objects(prediction: Prediction) -> Prediction {
    let objects = prediction.objects.unwrap_or_default();
    Prediction {
        objects: Some(objects),
        ..prediction
    }
}
