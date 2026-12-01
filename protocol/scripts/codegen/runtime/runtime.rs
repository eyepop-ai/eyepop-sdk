#![allow(dead_code, non_snake_case, clippy::all)]

use serde_json::{Map, Value};

#[derive(Debug, Clone, PartialEq)]
pub struct DecodeError(pub String);

fn fail<T>(message: String) -> std::result::Result<T, DecodeError> {
    Err(DecodeError(message))
}

fn parse_object(value: &Value) -> std::result::Result<&Map<String, Value>, DecodeError> {
    match value {
        Value::Object(map) => Ok(map),
        _ => fail(format!("expected an object, got {value}")),
    }
}

fn parse_string(value: &Value) -> std::result::Result<String, DecodeError> {
    match value {
        Value::String(text) => Ok(text.clone()),
        _ => fail(format!("expected a string, got {value}")),
    }
}

fn parse_integer(value: &Value) -> std::result::Result<i64, DecodeError> {
    let whole = match value {
        Value::Number(number) => number
            .as_i64()
            .map(i128::from)
            .or_else(|| number.as_u64().map(i128::from))
            .or_else(|| number.as_f64().filter(|f| f.is_finite() && f.fract() == 0.0).map(|f| f as i128)),
        _ => None,
    };
    match whole {
        Some(whole) if (INTEGER_MINIMUM..=INTEGER_MAXIMUM).contains(&whole) => Ok(whole as i64),
        _ => fail(format!("expected an integer from {INTEGER_MINIMUM} to {INTEGER_MAXIMUM}, got {value}")),
    }
}

fn parse_number(value: &Value) -> std::result::Result<f64, DecodeError> {
    match value.as_f64() {
        Some(number) if number.is_finite() => Ok(number),
        _ => fail(format!("expected a finite number, got {value}")),
    }
}

fn parse_boolean(value: &Value) -> std::result::Result<bool, DecodeError> {
    match value {
        Value::Bool(flag) => Ok(*flag),
        _ => fail(format!("expected a boolean, got {value}")),
    }
}

fn limit<T>(
    parse: impl Fn(&Value) -> std::result::Result<T, DecodeError>,
    measure: impl Fn(&T) -> f64,
    minimum: Option<f64>,
    exclusive_minimum: Option<f64>,
    exclusive_maximum: Option<f64>,
) -> impl Fn(&Value) -> std::result::Result<T, DecodeError> {
    move |value| {
        let parsed = parse(value)?;
        let size = measure(&parsed);
        if minimum.is_some_and(|bound| size < bound)
            || exclusive_minimum.is_some_and(|bound| size <= bound)
            || exclusive_maximum.is_some_and(|bound| size >= bound)
        {
            return fail(format!("{value} is out of range"));
        }
        Ok(parsed)
    }
}

fn exactly_one(obj: &Map<String, Value>, keys: &[&str]) -> std::result::Result<(), DecodeError> {
    let present = keys.iter().filter(|key| obj.contains_key(**key)).count();
    if present == 1 {
        Ok(())
    } else {
        fail(format!("expected exactly one of {keys:?}, got {present}"))
    }
}

fn within(value: &Value, levels: usize) -> bool {
    match value {
        Value::Object(map) => levels > 0 && map.values().all(|item| within(item, levels - 1)),
        Value::Array(items) => levels > 0 && items.iter().all(|item| within(item, levels - 1)),
        _ => true,
    }
}

fn put_number(out: &mut Map<String, Value>, key: &str, number: f64) {
    if out.get(key).and_then(Value::as_f64) != Some(number) {
        out.insert(key.to_string(), number_to_json(number));
    }
}

fn parse_free(value: &Value) -> std::result::Result<Map<String, Value>, DecodeError> {
    parse_object(value).cloned()
}

fn parse_const(expected: &'static str) -> impl Fn(&Value) -> std::result::Result<(), DecodeError> {
    move |value| match value {
        Value::String(text) if text == expected => Ok(()),
        _ => fail(format!("expected {expected:?}, got {value}")),
    }
}

fn parse_array<T>(
    item: impl Fn(&Value) -> std::result::Result<T, DecodeError>,
) -> impl Fn(&Value) -> std::result::Result<Vec<T>, DecodeError> {
    move |value| match value {
        Value::Array(elements) => elements.iter().map(&item).collect(),
        _ => fail(format!("expected an array, got {value}")),
    }
}

fn tolerant<T>(
    parse: impl Fn(&Value) -> std::result::Result<T, DecodeError>,
    empty: impl Fn(&Value) -> std::result::Result<T, DecodeError>,
) -> impl Fn(&Value) -> std::result::Result<T, DecodeError> {
    move |value| parse(value).or_else(|_| empty(value))
}

fn required<T>(
    obj: &Map<String, Value>,
    key: &str,
    parse: impl Fn(&Value) -> std::result::Result<T, DecodeError>,
) -> std::result::Result<T, DecodeError> {
    match obj.get(key) {
        Some(value) => parse(value),
        None => fail(format!("missing {key}")),
    }
}

fn optional<T>(
    obj: &Map<String, Value>,
    key: &str,
    parse: impl Fn(&Value) -> std::result::Result<T, DecodeError>,
) -> std::result::Result<Option<T>, DecodeError> {
    obj.get(key).map(parse).transpose()
}

fn number_to_json(number: f64) -> Value {
    if number.fract() == 0.0 && number.abs() < 9.0e15 {
        Value::from(number as i64)
    } else {
        Value::from(number)
    }
}
