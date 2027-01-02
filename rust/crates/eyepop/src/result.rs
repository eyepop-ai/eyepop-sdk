use serde_json::Value;

use crate::protocol::Prediction;
use crate::{Error, Source};

#[derive(Debug, Clone)]
#[non_exhaustive]
pub struct Result {
    pub source: Source,
    /// The source's place in the list it was run with. `None` outside a list.
    pub index: Option<usize>,
    pub predictions: Vec<Prediction>,
    /// The same predictions as EyePop sent them, with what `Prediction` has no member for.
    pub predictions_json: Vec<Value>,
    pub compute_units: f64,
    /// The recording the predictions belong to. Only from a source that records.
    pub media_id: Option<String>,
    /// Why an item of a list failed, which then has no predictions.
    pub error: Option<Error>,
}
