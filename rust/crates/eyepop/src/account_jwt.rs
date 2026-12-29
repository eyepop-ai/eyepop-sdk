use base64::Engine;
use base64::engine::general_purpose::URL_SAFE_NO_PAD;
use serde_json::Value;

const ACCOUNT_CLAIM: &str = "https://ident.eyepop.ai/account-uuid";

pub(crate) fn names_an_account(credential: &str) -> bool {
    let Some(claims) = claims_of(credential) else {
        return false;
    };
    let account_uuid = claims[ACCOUNT_CLAIM].as_str();
    let is_filled = |uuid: &str| !uuid.is_empty();
    account_uuid.is_some_and(is_filled)
}

fn claims_of(credential: &str) -> Option<Value> {
    let payload = credential.split('.').nth(1)?;
    let unpadded_payload = payload.trim_end_matches('=');
    let claims_json = URL_SAFE_NO_PAD.decode(unpadded_payload).ok()?;
    serde_json::from_slice(&claims_json).ok()
}
