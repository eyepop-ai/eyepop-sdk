use super::settings::Settings;
use std::time::Duration;

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub(crate) enum FirstRetry {
    AfterBackoff,
    /// No delay for the first failure of a series only, so repeated failures do not hammer the server.
    AtOnce,
}

pub(crate) fn delay(attempt: u32, random: f64, settings: &Settings) -> Duration {
    let ceiling = settings
        .initial_delay
        .saturating_mul(2u32.saturating_pow(attempt))
        .min(settings.cap_delay);
    // Not `clamp`, which keeps a NaN.
    let share = if random > 0.0 { random.min(1.0) } else { 0.0 };
    Duration::try_from_secs_f64(ceiling.as_secs_f64() * share).unwrap_or(ceiling)
}

/// The floor is a `Retry-After`, capped so a bad header cannot stall a Pipeline.
pub(crate) fn before_reconnect(
    attempt: u32,
    random: f64,
    floor: Option<Duration>,
    first: FirstRetry,
    settings: &Settings,
) -> Duration {
    if attempt == 0 && first == FirstRetry::AtOnce {
        return Duration::ZERO;
    }
    let floor = floor.unwrap_or_default().min(settings.cap_delay);
    delay(attempt, random, settings).max(floor)
}
