use serde::Deserialize;

use crate::Source;
use crate::protocol::Prediction;

#[derive(Deserialize)]
#[serde(rename_all = "camelCase")]
pub(crate) struct PhotoAnswer {
    predictions: Vec<Prediction>,
    #[serde(default)]
    milli_compute_units: f64,
}

pub(crate) fn result_of(source: Source, answer: PhotoAnswer) -> crate::Result {
    let predictions = answer.predictions.into_iter().map(with_objects).collect();
    crate::Result {
        source,
        predictions,
        compute_units: answer.milli_compute_units / 1000.0,
    }
}

fn with_objects(mut prediction: Prediction) -> Prediction {
    prediction.objects.get_or_insert_default();
    prediction
}
