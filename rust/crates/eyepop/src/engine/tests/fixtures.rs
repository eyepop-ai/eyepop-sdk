use crate::engine::supervision::Failure;
use serde_json::Value;
use std::path::PathBuf;
use std::time::Duration;

pub fn protocol_file(path: &str) -> String {
    let file = PathBuf::from(env!("CARGO_MANIFEST_DIR"))
        .join("../../../protocol")
        .join(path);
    std::fs::read_to_string(&file).unwrap_or_else(|error| panic!("{}: {error}", file.display()))
}

pub fn json(path: &str) -> Value {
    serde_json::from_str(&protocol_file(path)).unwrap()
}

pub fn load(file: &str) -> Vec<Value> {
    let cases = json(&format!("examples/{file}"))
        .as_array()
        .unwrap()
        .clone();
    assert!(!cases.is_empty(), "{file} has no cases");
    cases
}

/// Runs every case, so one failure does not hide another. A case marked as a Rust divergence must still fail.
pub fn replay(cases: &[Value], outcome: impl Fn(&Value) -> Result<(), String>) {
    let failures: Vec<String> = cases
        .iter()
        .filter_map(|case| {
            let name = text(&case["name"]);
            match (case["diverges"].get("rust"), outcome(case)) {
                (None, Err(problem)) => Some(format!("{name}: {problem}")),
                (Some(reason), Ok(())) => Some(format!(
                    "{name}: passes but is marked as a known Rust divergence ({reason}); remove the marker"
                )),
                _ => None,
            }
        })
        .collect();
    assert!(failures.is_empty(), "{}", failures.join("\n"));
}

pub fn text(value: &Value) -> String {
    value
        .as_str()
        .unwrap_or_else(|| panic!("{value} is not a string"))
        .to_string()
}

pub fn flag(value: &Value) -> bool {
    value.as_bool().unwrap_or(false)
}

pub fn millis(value: &Value) -> Option<Duration> {
    value.as_u64().map(Duration::from_millis)
}

pub fn failure(failure: &Value) -> Failure {
    let number = |key: &str| failure[key].as_u64().map(|n| u16::try_from(n).unwrap());
    match text(&failure["kind"]).as_str() {
        "exchange" => Failure::Exchange {
            status: number("status"),
            retry_after: millis(&failure["retryAfterMs"]),
        },
        "upgrade" => Failure::Upgrade {
            status: number("status"),
            retry_after: millis(&failure["retryAfterMs"]),
        },
        "closed" => Failure::SocketClosed {
            code: number("code"),
            reason: failure["reason"].as_str().map(str::to_string),
        },
        "unexpected" => Failure::Unexpected,
        "silent" => Failure::Silent,
        other => panic!("unknown failure kind {other}"),
    }
}
