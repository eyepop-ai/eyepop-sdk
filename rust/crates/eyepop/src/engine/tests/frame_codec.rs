use super::fixtures::{json, protocol_file, text};
use crate::engine::frame_codec::{Frame, decode, encode};
use crate::protocol::{Command, Message};
use serde_json::Value;
use std::path::PathBuf;

fn examples(folder: &str, prefix: &str) -> Vec<String> {
    let path = format!("examples/{folder}");
    let directory = PathBuf::from(env!("CARGO_MANIFEST_DIR"))
        .join("../../../protocol")
        .join(&path);
    let names = std::fs::read_dir(directory)
        .unwrap()
        .map(|entry| entry.unwrap().file_name().into_string().unwrap());
    let files: Vec<String> = names
        .filter(|name| name.starts_with(prefix))
        .map(|name| format!("{path}/{name}"))
        .collect();
    assert!(!files.is_empty(), "no {prefix} file in {path}");
    files
}

fn frame(text: &str) -> Frame {
    Frame::Text(text.to_string())
}

fn is_unknown(text: &str) -> bool {
    matches!(decode(&frame(text)), Ok(Message::Unknown(_)))
}

#[test]
fn every_example_command_is_a_text_frame_with_the_same_json() {
    for file in examples("valid", "command-") {
        let want = json(&file);

        let Frame::Text(text) = encode(&Command::from_json(&want).unwrap()) else {
            panic!("{file} is not a text frame");
        };

        assert_eq!(
            serde_json::from_str::<Value>(&text).unwrap(),
            want,
            "{file}"
        );
    }
}

#[test]
fn every_example_message_decodes_to_the_same_json() {
    for file in examples("valid", "message-") {
        assert_eq!(
            decode(&frame(&protocol_file(&file))).unwrap().to_json(),
            json(&file),
            "{file}"
        );
    }
}

#[test]
fn a_message_of_a_type_the_sdk_does_not_know_is_unknown() {
    assert!(is_unknown(r#"{"type":"from-the-future","id":"s1"}"#));
}

#[test]
fn a_message_only_the_sdk_makes_is_unknown_when_the_server_sends_it() {
    for file in examples("invalid", "message-reconnect") {
        assert!(is_unknown(&protocol_file(&file)), "{file}");
    }
}

#[test]
fn every_type_of_the_message_schema_is_known_so_a_message_with_wrong_fields_is_malformed() {
    let variants = json("schema/message.json")["oneOf"]
        .as_array()
        .unwrap()
        .clone();
    for variant in variants {
        let schema = json(&format!("schema/{}", text(&variant["$ref"])));
        let tag = text(&schema["properties"]["type"]["const"]);
        assert!(!is_unknown(&format!(r#"{{"type":"{tag}"}}"#)), "{tag}");
    }
}

#[test]
fn a_frame_that_is_not_a_message_is_malformed() {
    for text in [
        "not json",
        "",
        "[1,2]",
        "42",
        r#"{"id":"s1"}"#,
        r#"{"type":7}"#,
        r#"{"type":"end","id":"s1"}"#,
        r#"{"type":"send","id":"s1","credit":"many"}"#,
        r#"{"type":"error","id":"s1"}"#,
    ] {
        assert!(decode(&frame(text)).is_err(), "{text}");
    }
}

#[test]
fn a_malformed_frame_says_what_is_wrong_without_its_content() {
    let malformed = decode(&frame(r#"{"type":"end","id":7,"secret":"s3cret"}"#)).unwrap_err();

    assert_eq!(
        malformed.0,
        "a end message is missing a field or holds a wrong one"
    );
}

#[test]
fn a_binary_frame_from_the_server_is_malformed() {
    assert!(decode(&Frame::Binary(vec![1, 2, 3])).is_err());
}

#[test]
fn a_known_message_nested_deeper_than_the_protocol_allows_is_malformed() {
    let nested = format!("{}{}", "[".repeat(100), "]".repeat(100));

    assert!(decode(&frame(&format!(r#"{{"type":"done","extra":{nested}}}"#))).is_err());
    assert!(is_unknown(&format!(
        r#"{{"type":"from-the-future","extra":{nested}}}"#
    )));
}

#[test]
fn nesting_beyond_what_the_parser_allows_is_malformed_not_a_crash() {
    let nested = format!("{}{}", "[".repeat(100_000), "]".repeat(100_000));

    assert!(decode(&frame(&nested)).is_err());
}

#[test]
fn a_cut_or_changed_message_never_panics() {
    for file in examples("valid", "message-") {
        let sample: Vec<char> = protocol_file(&file).chars().collect();
        for at in 0..sample.len() {
            let _ = decode(&frame(&sample[..at].iter().collect::<String>()));
            for replacement in ['"', '{', ']', '\\', '9', '\0', '\u{1F600}'] {
                let mut changed = sample.clone();
                changed[at] = replacement;
                let _ = decode(&frame(&changed.iter().collect::<String>()));
            }
        }
    }
}
