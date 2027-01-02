use serde_json::Value;

use crate::Source;
use crate::protocol::Prediction;

#[derive(Debug, Clone)]
#[non_exhaustive]
pub struct Result {
    pub source: Source,
    pub predictions: Vec<Prediction>,
    /// The same predictions as EyePop sent them, with what `Prediction` has no member for.
    pub predictions_json: Vec<Value>,
    pub compute_units: f64,
}
