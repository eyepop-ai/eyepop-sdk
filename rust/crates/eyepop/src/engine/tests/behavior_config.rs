use super::fixtures::{self, text};
use crate::engine::config::{Auth, ConfigArgs, ResolvedConfig, from_environment};
use crate::engine::error::{Error, ErrorKind};
use serde_json::{Value, json};
use std::time::Duration;

#[test]
fn every_config_case_has_its_stated_outcome() {
    fixtures::replay(&fixtures::load("config.json"), outcome);
}

fn outcome(case: &Value) -> Result<(), String> {
    let environment = case["env"]
        .as_object()
        .unwrap()
        .iter()
        .map(|(name, value)| (name.clone(), text(value)))
        .collect();
    let arg = |key: &str| case["args"][key].as_str().map(str::to_string);
    let args = ConfigArgs {
        pipeline_url: arg("pipelineUrl"),
        auth_url: arg("authUrl"),
        api_key: arg("apiKey"),
        account_uuid: arg("accountUuid"),
        give_up_after: match case["args"].get("giveUpMs") {
            Some(ms) => Some(Duration::from_millis(
                ms.as_u64().ok_or("a Duration cannot be negative")?,
            )),
            None => None,
        },
    };

    match (
        from_environment(&environment, &args),
        case.get("config"),
        case.get("error"),
    ) {
        (Ok(config), Some(want), None) => {
            let got = written(&config);
            if got == *want {
                Ok(())
            } else {
                Err(format!("config is {got}, want {want}"))
            }
        }
        (Err(error), None, Some(want)) => refusal(&error, want),
        (Ok(_), ..) => Err("built a config, want an error".to_string()),
        (Err(error), ..) => Err(format!("refused with {error:?}, want a config")),
    }
}

fn refusal(error: &Error, want: &Value) -> Result<(), String> {
    if error.kind != ErrorKind::InvalidConfig || want["kind"] != "invalid_config" {
        return Err(format!(
            "refused with {:?}, want {}",
            error.kind, want["kind"]
        ));
    }
    match want["messageLacks"]
        .as_array()
        .unwrap()
        .iter()
        .map(text)
        .find(|secret| error.message.contains(secret))
    {
        Some(secret) => Err(format!("the message echoes {secret:?}")),
        None => Ok(()),
    }
}

fn written(config: &ResolvedConfig) -> Value {
    let auth = match &config.auth {
        Auth::Anonymous => json!({"kind": "anonymous"}),
        Auth::Exchange { auth_url, api_key } => {
            json!({"kind": "exchange", "authUrl": without_slash(auth_url), "apiKey": api_key})
        }
    };
    let mut written = json!({
        "pipelineUrl": without_slash(&config.pipeline_url),
        "auth": auth,
        "giveUpMs": u64::try_from(config.give_up_after.as_millis()).unwrap(),
    });
    if let Some(uuid) = &config.account_uuid {
        written["accountUuid"] = json!(uuid);
    }
    written
}

// A host may or may not write the "/" of an empty path.
fn without_slash(url: &str) -> &str {
    url.strip_suffix('/').unwrap_or(url)
}
