use crate::Source;
use crate::protocol::Prediction;

#[derive(Debug, Clone)]
#[non_exhaustive]
pub struct Result {
    pub source: Source,
    pub predictions: Vec<Prediction>,
    pub compute_units: f64,
}
