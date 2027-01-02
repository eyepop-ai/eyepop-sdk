use serde::Deserialize;
use serde_json::Value;

use crate::protocol::Prediction;
use crate::{Error, ErrorCode, Source};

#[derive(Deserialize)]
#[serde(rename_all = "camelCase")]
pub(crate) struct PhotoAnswer {
    predictions: Vec<Value>,
    #[serde(default)]
    milli_compute_units: f64,
}

pub(crate) fn result_of(source: Source, answer: PhotoAnswer) -> Result<crate::Result, Error> {
    let typed_predictions = answer.predictions.iter().map(prediction_of);
    let predictions = typed_predictions.collect::<Result<_, _>>()?;
    Ok(crate::Result {
        source,
        predictions,
        predictions_json: answer.predictions,
        compute_units: answer.milli_compute_units / 1000.0,
    })
}

fn prediction_of(json: &Value) -> Result<Prediction, Error> {
    let not_understood =
        |cause: serde_json::Error| Error::own(ErrorCode::UnexpectedAnswer).caused_by(cause);
    let prediction = Prediction::deserialize(json).map_err(not_understood)?;
    Ok(with_objects(prediction))
}

fn with_objects(prediction: Prediction) -> Prediction {
    let objects = prediction.objects.unwrap_or_default();
    Prediction {
        objects: Some(objects),
        ..prediction
    }
}
