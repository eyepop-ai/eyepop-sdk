use crate::protocol::{Command, Message};
use serde_json::Value;
use std::fs;

const EXAMPLES: &str = concat!(env!("CARGO_MANIFEST_DIR"), "/../../../protocol/examples");

enum Raw {
    Number(String),
    Array(Vec<Raw>),
    Object(Vec<(String, Raw)>),
    Leaf(Value),
}

fn skip_space(bytes: &[u8], at: &mut usize) {
    while *at < bytes.len() && bytes[*at].is_ascii_whitespace() {
        *at += 1;
    }
}

fn parse_raw(text: &str, at: &mut usize) -> Raw {
    let bytes = text.as_bytes();
    skip_space(bytes, at);
    let start = *at;
    match bytes[start] {
        b'[' | b'{' => {
            *at += 1;
            let mut items = Vec::new();
            loop {
                skip_space(bytes, at);
                match bytes[*at] {
                    b']' | b'}' => break *at += 1,
                    b',' => *at += 1,
                    _ if bytes[start] == b'{' => {
                        let Raw::Leaf(Value::String(key)) = parse_raw(text, at) else {
                            panic!("object key is not a string");
                        };
                        skip_space(bytes, at);
                        *at += 1;
                        let item = parse_raw(text, at);
                        // Last wins, as the wire rules require for a repeated key.
                        items.retain(|(existing, _)| *existing != key);
                        items.push((key, item));
                    }
                    _ => items.push((String::new(), parse_raw(text, at))),
                }
            }
            if bytes[start] == b'{' {
                Raw::Object(items)
            } else {
                Raw::Array(items.into_iter().map(|(_, item)| item).collect())
            }
        }
        b'"' => {
            *at += 1;
            while bytes[*at] != b'"' {
                *at += if bytes[*at] == b'\\' { 2 } else { 1 };
            }
            *at += 1;
            Raw::Leaf(serde_json::from_str(&text[start..*at]).unwrap())
        }
        b'-' | b'0'..=b'9' => {
            while *at < bytes.len()
                && matches!(bytes[*at], b'-' | b'+' | b'.' | b'e' | b'E' | b'0'..=b'9')
            {
                *at += 1;
            }
            Raw::Number(text[start..*at].to_string())
        }
        _ => {
            while *at < bytes.len() && bytes[*at].is_ascii_alphabetic() {
                *at += 1;
            }
            Raw::Leaf(serde_json::from_str(&text[start..*at]).unwrap())
        }
    }
}

// serde_json reads numbers as f64, which would hide digit loss; compare the
// written tokens by value (1.0, 1e0 and 1 are one number) instead.
fn normalized_number(token: &str) -> String {
    let (mantissa, exponent) = token.split_once(['e', 'E']).unwrap_or((token, "0"));
    let mut exponent: i64 = exponent.parse().unwrap();
    let (sign, mantissa) = mantissa
        .strip_prefix('-')
        .map_or(("", mantissa), |m| ("-", m));
    let (whole, fraction) = mantissa.split_once('.').unwrap_or((mantissa, ""));
    let digits = format!("{whole}{fraction}");
    let digits = digits.trim_start_matches('0');
    if digits.is_empty() {
        return "0".to_string();
    }
    let significant = digits.trim_end_matches('0');
    exponent += (digits.len() - significant.len()) as i64 - fraction.len() as i64;
    format!("{sign}{significant}e{exponent}")
}

fn same(a: &Value, b: &Raw) -> bool {
    match (a, b) {
        (Value::Number(x), Raw::Number(y)) => {
            normalized_number(&x.to_string()) == normalized_number(y)
        }
        (Value::Array(x), Raw::Array(y)) => {
            x.len() == y.len() && x.iter().zip(y).all(|(a, b)| same(a, b))
        }
        (Value::Object(x), Raw::Object(y)) => {
            x.len() == y.len()
                && y.iter()
                    .all(|(key, b)| x.get(key).is_some_and(|a| same(a, b)))
        }
        (a, Raw::Leaf(b)) => a == b,
        _ => false,
    }
}

fn problem(case: &Value, text: &str) -> Option<String> {
    let mut reader = serde_json::Deserializer::from_str(text);
    reader.disable_recursion_limit();
    let data: Value = match reader.into_iter().next() {
        Some(Ok(data)) => data,
        Some(Err(error)) => return Some(error.to_string()),
        None => return Some("empty text".to_string()),
    };
    let (unknown, encoded) = if case["union"] == "command" {
        let command = Command::decode(&data);
        (matches!(command, Command::Unknown(_)), command.to_json())
    } else {
        let message = Message::decode(&data);
        (matches!(message, Message::Unknown(_)), message.to_json())
    };
    let variant = if unknown {
        "Unknown"
    } else {
        encoded["type"].as_str().unwrap()
    };
    if case["variant"] != variant {
        return Some(format!("decoded to {variant}, want {}", case["variant"]));
    }
    if same(&encoded, &parse_raw(text, &mut 0)) != case["unchanged"].as_bool().unwrap() {
        return Some(format!(
            "encoded {encoded}, want unchanged = {}",
            case["unchanged"]
        ));
    }
    if let Some(keeps) = case["keeps"].as_str() {
        if !encoded.to_string().contains(keeps) {
            return Some(format!("encoded {encoded}, want it to contain {keeps}"));
        }
    }
    None
}

// One test replays every case so a failure lists all of them; fixtures nest
// arrays thousands of levels deep, which overflows a test thread's default stack.
#[test]
fn every_decoding_case_has_its_stated_outcome() {
    std::thread::Builder::new()
        .stack_size(256 << 20)
        .spawn(replay_every_case)
        .unwrap()
        .join()
        .unwrap_or_else(|panic| std::panic::resume_unwind(panic));
}

fn replay_every_case() {
    let listing = fs::read_to_string(format!("{EXAMPLES}/decoding.json")).unwrap();
    let cases: Vec<Value> = serde_json::from_str(&listing).unwrap();
    // An independent count catches a dropped case; the floor catches cases deleted from the file.
    assert_eq!(cases.len(), listing.matches("\"union\"").count());
    assert!(cases.len() >= 100, "found only {} cases", cases.len());
    let mut failures = Vec::new();
    for case in &cases {
        let (name, text) = match case["file"].as_str() {
            Some(file) => (
                file,
                fs::read_to_string(format!("{EXAMPLES}/{file}")).unwrap(),
            ),
            None => (
                case["name"].as_str().unwrap(),
                case["text"].as_str().unwrap().to_string(),
            ),
        };
        let rule = case["rule"]
            .as_str()
            .map_or(String::new(), |rule| format!("wire rule {rule}: "));
        match (case["diverges"].get("rust"), problem(case, &text)) {
            (Some(reason), None) => failures.push(format!(
                "{name}: {rule}passes but carries a Rust diverges marker ({reason}); remove the marker"
            )),
            (None, Some(problem)) => failures.push(format!("{name}: {rule}{problem}")),
            _ => {}
        }
    }
    assert!(failures.is_empty(), "{}", failures.join("\n"));
}

#[test]
fn a_field_set_to_none_is_removed_from_the_retained_json() {
    let data: Value = serde_json::from_str(r#"{"type":"setSource","id":"s1","url":"u"}"#).unwrap();
    let Command::SetSource(mut source) = Command::decode(&data) else {
        panic!("not a setSource");
    };
    source.url = None;
    source.asset_uuid = Some("a".to_string());

    let expected: Value =
        serde_json::from_str(r#"{"type":"setSource","id":"s1","assetUuid":"a"}"#).unwrap();
    assert_eq!(Command::SetSource(source).to_json(), expected);
}
