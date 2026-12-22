use crate::protocol::{Command, DecodeError, Message, SetSource};
use serde_json::{Map, Value};

const CHUNK: u8 = 0x01;
const COMBINED: u8 = 0x02;

#[derive(Debug, Clone, PartialEq, Eq)]
pub(crate) enum Frame {
    Text(String),
    Binary(Vec<u8>),
}

/// Why a frame is not a message. The socket stays open.
#[derive(Debug, Clone, PartialEq, Eq)]
pub(crate) struct Malformed(pub String);

pub(crate) fn encode(command: &Command) -> Frame {
    Frame::Text(command.to_json().to_string())
}

pub(crate) fn chunk(media: &[u8]) -> Frame {
    Frame::Binary([&[CHUNK], media].concat())
}

pub(crate) fn combined(header: &SetSource, media: &[u8]) -> Frame {
    let header = header.to_json().to_string();
    // The format has no room for the length of a header over 4 GiB.
    let length = u32::try_from(header.len()).unwrap_or(u32::MAX);
    Frame::Binary(
        [
            &[COMBINED],
            length.to_be_bytes().as_slice(),
            header.as_bytes(),
            media,
        ]
        .concat(),
    )
}

pub(crate) fn decode(frame: &Frame) -> Result<Message, Malformed> {
    let Frame::Text(text) = frame else {
        return Err(malformed("the server sent a binary frame"));
    };
    let value: Value = serde_json::from_str(text).map_err(|_| malformed("not JSON"))?;
    let Some(tag) = value.get("type").and_then(Value::as_str) else {
        return Err(malformed("not an object with a string type"));
    };
    let message = Message::decode(&value);
    if matches!(message, Message::Unknown(_)) && Message::from_json(&value).err() != unknown_type()
    {
        return Err(Malformed(format!(
            "a {tag} message is missing a field or holds a wrong one"
        )));
    }
    Ok(message)
}

// The generated decoder refuses an object with no type in the same words as a type it does not know, so the known types need no
// second list here.
fn unknown_type() -> Option<DecodeError> {
    Message::from_json(&Value::Object(Map::new())).err()
}

fn malformed(reason: &str) -> Malformed {
    Malformed(reason.to_string())
}
