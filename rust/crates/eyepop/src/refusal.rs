use serde_json::Value;

use crate::{Error, ErrorCode};

pub(crate) fn refusal_of(status: u16, body: &str) -> Error {
    let answer: Value = serde_json::from_str(body).unwrap_or_default();
    let message = answer["message"].as_str();
    let body_code = answer["error"].as_str().filter(|error| is_code(error));
    if let Some(body_code) = body_code {
        let code = ErrorCode::from(body_code);
        return worded(code, message);
    }
    let code = code_of(status);
    let nested_message = answer["error"]["message"].as_str();
    let words = message.or(nested_message).unwrap_or(body);
    worded(code, Some(words))
}

fn worded(code: ErrorCode, words: Option<&str>) -> Error {
    match words.filter(|words| !words.is_empty()) {
        Some(words) => Error::new(code, words.to_owned()),
        None => Error::own(code),
    }
}

fn is_code(error: &str) -> bool {
    let starts_with_a_letter = error.starts_with(|first: char| first.is_ascii_lowercase());
    starts_with_a_letter
        && error
            .bytes()
            .all(|byte| byte.is_ascii_lowercase() || byte.is_ascii_digit() || byte == b'_')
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

    #[test]
    fn a_code_in_the_body_names_the_refusal_over_its_status() {
        let refusal = refusal_of(400, r#"{"error":"invalid_pop","message":"no such step"}"#);

        assert_eq!(refusal.code, ErrorCode::InvalidPop);
        assert_eq!(refusal.message, "no such step");
    }

    #[test]
    fn without_a_code_the_status_names_the_refusal() {
        let body = r#"{"error":"AUTH_001"}"#;
        let codes = [400, 401, 403, 404, 429, 500, 502, 503, 504]
            .map(|status| refusal_of(status, body).code);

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
