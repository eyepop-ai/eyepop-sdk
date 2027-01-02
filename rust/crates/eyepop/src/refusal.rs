use serde_json::Value;

use crate::{Error, ErrorCode};

pub(crate) fn refusal_of(code_field: &str, status: u16, body: &str) -> Error {
    let answer: Value = serde_json::from_str(body).unwrap_or_default();
    let message = answer["message"].as_str();
    let code_text = answer[code_field].as_str();
    let reads_as_code = |error: &&str| is_code(error);
    let body_code = code_text.filter(reads_as_code);
    if let Some(body_code) = body_code {
        let code = ErrorCode::from(body_code);
        return worded(code, message);
    }
    let code = code_of(status);
    let nested_message = answer["error"]["message"].as_str();
    let words = message.or(nested_message).unwrap_or(body);
    let chosen_words = Some(words);
    worded(code, chosen_words)
}

fn worded(code: ErrorCode, words: Option<&str>) -> Error {
    let is_filled = |words: &&str| !words.is_empty();
    match words.filter(is_filled) {
        Some(words) => {
            let message = words.to_owned();
            Error::new(code, message)
        }
        None => Error::own(code),
    }
}

fn is_code(error: &str) -> bool {
    let is_lowercase = |first: char| first.is_ascii_lowercase();
    let starts_with_a_letter = error.starts_with(is_lowercase);
    starts_with_a_letter && error.as_bytes().iter().all(is_code_byte)
}

fn is_code_byte(byte: &u8) -> bool {
    byte.is_ascii_lowercase() || byte.is_ascii_digit() || *byte == b'_'
}

fn code_of(status: u16) -> ErrorCode {
    match status {
        400 => ErrorCode::AccountRequired,
        401 => ErrorCode::Unauthorized,
        403 => ErrorCode::Forbidden,
        429 => ErrorCode::RateLimited,
        502 | 504 => ErrorCode::ConnectionFailed,
        503 => ErrorCode::Overloaded,
        ..500 => ErrorCode::InvalidRequest,
        _ => ErrorCode::InternalError,
    }
}

#[cfg(test)]
mod tests {
    use super::refusal_of;
    use crate::ErrorCode;

    const INVALID_POP: &str = r#"{"error":"invalid_pop","message":"no such step"}"#;

    #[test]
    fn a_code_in_the_body_names_the_refusal_over_its_status() {
        let refusal = refusal_of("error", 400, INVALID_POP);

        assert_eq!(refusal.code, ErrorCode::InvalidPop);
    }

    #[test]
    fn a_refusal_says_what_the_server_said() {
        let refusal = refusal_of("error", 400, INVALID_POP);

        assert_eq!(refusal.message, "no such step");
    }

    #[test]
    fn without_a_code_the_status_names_the_refusal() {
        let body = r#"{"error":"AUTH_001"}"#;
        let statuses = [400, 401, 403, 404, 429, 500, 502, 503, 504];
        let code_for = |status| refusal_of("error", status, body).code;

        let codes = statuses.map(code_for);

        assert_eq!(
            codes,
            [
                ErrorCode::AccountRequired,
                ErrorCode::Unauthorized,
                ErrorCode::Forbidden,
                ErrorCode::InvalidRequest,
                ErrorCode::RateLimited,
                ErrorCode::InternalError,
                ErrorCode::ConnectionFailed,
                ErrorCode::Overloaded,
                ErrorCode::ConnectionFailed,
            ]
        );
    }
}
