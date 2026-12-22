use super::fixtures::{self, flag};
use crate::engine::error::Error;
use crate::engine::supervision::{Facts, TokenRefusal, Verdict, classify};
use serde_json::{Value, json};

#[test]
fn every_classify_case_has_its_stated_verdict() {
    fixtures::replay(&fixtures::load("classify.json"), outcome);
}

fn outcome(case: &Value) -> Result<(), String> {
    let facts = &case["facts"];
    let verdict = classify(
        fixtures::failure(&case["failure"]),
        Facts {
            pop_pending: flag(&facts["popPending"]),
            upgrade_retried: flag(&facts["upgradeRetried"]),
            has_work: flag(&facts["hasWork"]),
        },
    );
    let (got, want) = (written(&verdict), without_absent(&case["verdict"]));
    if got == want {
        Ok(())
    } else {
        Err(format!("verdict is {got}, want {want}"))
    }
}

fn written(verdict: &Verdict) -> Value {
    let cause = |error: &Error| error.cause().to_json();
    without_absent(&match verdict {
        Verdict::Retry {
            cause: error,
            floor,
        } => json!({
            "kind": "retry",
            "cause": cause(error),
            "floorMs": floor.map(|floor| floor.as_millis() as u64),
        }),
        Verdict::RetryWithNewToken {
            cause: error,
            refusal,
        } => json!({
            "kind": "retry",
            "cause": cause(error),
            "immediate": true,
            "forceExchange": true,
            "upgradeRetry": *refusal == TokenRefusal::AtUpgrade,
        }),
        Verdict::Terminal(error) => json!({"kind": "terminal", "cause": cause(error)}),
        Verdict::PopStopped(error) => json!({"kind": "popStopped", "cause": cause(error)}),
        Verdict::Idle => json!({"kind": "idle"}),
    })
}

// In a fixture an absent flag is false and an absent value is null.
fn without_absent(verdict: &Value) -> Value {
    let mut verdict = verdict.as_object().unwrap().clone();
    verdict.retain(|_, value| !matches!(value, Value::Null | Value::Bool(false)));
    Value::Object(verdict)
}
