use crate::Source;
use crate::protocol::Prediction;

/// One answer of a run, in the same shape for every source.
#[derive(Debug, Clone)]
#[non_exhaustive]
pub struct Result {
    /// What was passed in.
    pub source: Source,
    /// What the Pop found. Each prediction's `objects` is a list, empty when nothing was found.
    pub predictions: Vec<Prediction>,
    /// The compute units used.
    pub compute_units: f64,
}
