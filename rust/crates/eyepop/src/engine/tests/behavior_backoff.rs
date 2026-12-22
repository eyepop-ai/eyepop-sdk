use super::fixtures::{self, flag, millis};
use crate::engine::backoff::{FirstRetry, before_reconnect};
use crate::engine::settings::Settings;
use serde_json::Value;

#[test]
fn every_backoff_case_has_its_stated_delay() {
    fixtures::replay(&fixtures::load("backoff.json"), outcome);
}

fn outcome(case: &Value) -> Result<(), String> {
    let defaults = Settings::default();
    let settings = Settings {
        initial_delay: millis(&case["settings"]["initialMs"]).unwrap_or(defaults.initial_delay),
        cap_delay: millis(&case["settings"]["capMs"]).unwrap_or(defaults.cap_delay),
        ..defaults
    };
    let first = if flag(&case["immediate"]) {
        FirstRetry::AtOnce
    } else {
        FirstRetry::AfterBackoff
    };

    let got = before_reconnect(
        u32::try_from(case["attempt"].as_u64().unwrap()).unwrap(),
        case["random"].as_f64().unwrap(),
        millis(&case["floorMs"]),
        first,
        &settings,
    );

    let want = millis(&case["delayMs"]).unwrap();
    if got == want {
        Ok(())
    } else {
        Err(format!("delayed {got:?}, want {want:?}"))
    }
}
