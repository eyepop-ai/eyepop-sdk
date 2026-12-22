use super::fixtures::{self, text};
use crate::engine::ability::{AbilityName, parse};
use serde_json::{Value, json};

#[test]
fn every_ability_case_has_its_stated_outcome() {
    fixtures::replay(&fixtures::load("ability.json"), outcome);
}

fn outcome(case: &Value) -> Result<(), String> {
    let (key, got) = match parse(&text(&case["value"])) {
        Ok(AbilityName::Alias(alias)) => ("sends", json!({"ability": alias})),
        Ok(AbilityName::Uuid(uuid)) => ("sends", json!({"abilityUuid": uuid})),
        Err(error) => ("error", json!({"kind": error.kind.wire_name()})),
    };

    if case.get(key) == Some(&got) {
        Ok(())
    } else {
        Err(format!("{key} is {got}, want {case}"))
    }
}

#[test]
fn a_refused_name_is_told_to_add_a_tag() {
    let error = parse("eyepop.person").unwrap_err();

    assert!(
        error
            .message
            .contains("add one, such as eyepop.person:latest")
    );
}
