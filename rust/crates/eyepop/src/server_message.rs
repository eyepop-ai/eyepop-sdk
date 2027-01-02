use serde::Deserialize;
use serde_json::Value;

use crate::http::not_understood;
use crate::protocol::Message;
use crate::{Error, ErrorCode};

const KNOWN_TYPES: [&str; 13] = [
    "credit",
    "done",
    "dropped",
    "end",
    "error",
    "pong",
    "prediction",
    "result",
    "send",
    "start",
    "status",
    "usage",
    "warning",
];

#[derive(Debug)]
pub(crate) struct ServerMessage {
    pub(crate) message: Message,
    /// `Message` types only what the schema knows, so a prediction is also kept as it came.
    pub(crate) prediction_json: Option<Value>,
}

/// `None` is a message of a type added after this SDK, which is skipped so that it breaks nobody.
pub(crate) fn server_message_of(text: &str) -> Result<Option<ServerMessage>, Error> {
    let mut json: Value = serde_json::from_str(text).map_err(not_understood)?;
    let Some(message_type) = json["type"].as_str() else {
        let untyped = Error::own(ErrorCode::UnexpectedAnswer);
        return Err(untyped);
    };
    if !KNOWN_TYPES.contains(&message_type) {
        return Ok(None);
    }
    let message = Message::deserialize(&json).map_err(not_understood)?;
    let prediction_json = json.get_mut("prediction").map(Value::take);
    Ok(Some(ServerMessage {
        message,
        prediction_json,
    }))
}

pub(crate) fn source_id_of(message: &Message) -> Option<&str> {
    match message {
        Message::Credit { id, .. }
        | Message::Dropped { id, .. }
        | Message::End { id, .. }
        | Message::Pong { id }
        | Message::Prediction { id, .. }
        | Message::PurpleResult { id }
        | Message::Send { id, .. }
        | Message::Start { id, .. }
        | Message::Status { id, .. }
        | Message::Usage { id, .. }
        | Message::Warning { id, .. } => Some(id),
        Message::Error { id, .. } => id.as_deref(),
        Message::Done => None,
    }
}

#[cfg(test)]
mod tests {
    use super::server_message_of;
    use crate::ErrorCode;

    #[test]
    fn a_message_of_an_unknown_type_is_skipped() {
        let received = server_message_of(r#"{"type":"newer","id":"source-1"}"#);

        assert!(matches!(received, Ok(None)), "{received:?}");
    }

    #[test]
    fn a_message_that_cannot_be_read_is_an_unexpected_answer() {
        let unreadable = ["<html>", "{}", r#"{"type":"end","id":"source-1"}"#];
        let code_for = |text| server_message_of(text).err().map(|failure| failure.code);

        let codes = unreadable.map(code_for);

        let unexpected = Some(ErrorCode::UnexpectedAnswer);
        assert_eq!(codes, [unexpected.clone(), unexpected.clone(), unexpected]);
    }
}
