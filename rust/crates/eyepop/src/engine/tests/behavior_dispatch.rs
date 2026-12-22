use super::fixtures::{self, text};
use crate::engine::dispatch::{Call, EventType, MessageType, Notice, Registration, Topic, calls};
use serde_json::Value;

#[test]
fn every_dispatch_case_calls_its_stated_handlers() {
    fixtures::replay(&fixtures::load("dispatch.json"), outcome);
}

fn outcome(case: &Value) -> Result<(), String> {
    let items = |key: &str| case[key].as_array().unwrap().iter();
    let registrations: Vec<Registration> = items("handlers")
        .map(|handler| Registration {
            handler_id: text(&handler["id"]),
            topic: topic(&text(&handler["on"])),
        })
        .collect();
    let want: Vec<Call> = items("calls")
        .map(|call| Call {
            handler_id: text(&call["handler"]),
            run_id: call["run"].as_str().map(str::to_string),
        })
        .collect();

    let got: Vec<Call> = items("notices")
        .flat_map(|item| calls(&registrations, &notice(item)))
        .collect();

    if got == want {
        Ok(())
    } else {
        Err(format!("called {got:?}, want {want:?}"))
    }
}

fn notice(notice: &Value) -> Notice {
    let name = notice.get("message").or(notice.get("event")).unwrap();
    match topic(&text(name)) {
        Topic::Message(message) => Notice::Message {
            message,
            run_id: text(&notice["run"]),
        },
        Topic::Event(event) => Notice::Event(event),
    }
}

fn topic(name: &str) -> Topic {
    match name {
        "start" => Topic::Message(MessageType::Start),
        "prediction" => Topic::Message(MessageType::Prediction),
        "dropped" => Topic::Message(MessageType::Dropped),
        "usage" => Topic::Message(MessageType::Usage),
        "end" => Topic::Message(MessageType::End),
        "queued" => Topic::Message(MessageType::Queued),
        "retrying" => Topic::Message(MessageType::Retrying),
        "reconnecting" => Topic::Message(MessageType::Reconnecting),
        "reconnected" => Topic::Message(MessageType::Reconnected),
        "opened" => Topic::Event(EventType::Opened),
        "closed" => Topic::Event(EventType::Closed),
        "failed" => Topic::Event(EventType::Failed),
        other => panic!("unknown notice type {other}"),
    }
}
