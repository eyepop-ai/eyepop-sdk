use serde::Serialize;
use serde_json::Value;

use crate::Pop;
use crate::protocol::{OperatorType, PopComponent, PopForward, PopForwardOperator};

/// A pop to run: an ability's name, a `Pop`, or a pop's JSON, which is sent as it is.
#[derive(Debug, Clone, Serialize)]
#[serde(untagged)]
pub enum PopInput {
    Typed(Box<Pop>),
    Json(Value),
}

impl From<Pop> for PopInput {
    fn from(pop: Pop) -> Self {
        let boxed_pop = Box::new(pop);
        Self::Typed(boxed_pop)
    }
}

impl From<Value> for PopInput {
    fn from(json: Value) -> Self {
        Self::Json(json)
    }
}

impl From<&str> for PopInput {
    fn from(ability: &str) -> Self {
        let pop = Pop::from(ability);
        Self::from(pop)
    }
}

impl From<&str> for Pop {
    fn from(ability: &str) -> Self {
        let inference = PopComponent::inference(ability, None);
        Self::from(inference)
    }
}

impl From<PopComponent> for Pop {
    fn from(component: PopComponent) -> Self {
        Self {
            components: vec![component],
            defaults: None,
            depth_map: None,
            post_transform: None,
        }
    }
}

impl PopComponent {
    /// An ability's name without a tag means its `latest`.
    pub fn inference(ability: &str, forward: Option<PopForward>) -> Self {
        let tagged_ability = if ability.contains(':') {
            ability.to_owned()
        } else {
            format!("{ability}:latest")
        };
        Self::Inference {
            ability: Some(tagged_ability),
            ability_uuid: None,
            category_name: None,
            classes: None,
            confidence_threshold: None,
            forward,
            hidden: None,
            id: None,
            inference_types: None,
            multi_class: None,
            object_area_threshold: None,
            params: None,
            target_fps: None,
            top_k: None,
            top_k_classes: None,
            to_world: None,
            video_chunk_length_seconds: None,
            video_chunk_overlap: None,
        }
    }
}

impl PopForward {
    /// Runs the targets on each object, cut out of the frame.
    pub fn crop(targets: Vec<PopComponent>) -> Self {
        let operator = PopForwardOperator {
            crop: None,
            include_classes: None,
            select: None,
            pop_forward_operator_type: Some(OperatorType::Crop),
        };
        Self {
            operator: Some(operator),
            targets,
        }
    }
}

#[cfg(test)]
mod tests {
    use serde_json::json;

    use super::PopInput;
    use crate::Pop;
    use crate::protocol::{PopComponent, PopForward};

    #[test]
    fn a_typed_crop_pop_is_sent_as_its_json_form() {
        let body_points = PopComponent::inference("eyepop.person.2d-body-points:1.0", None);
        let crop = PopForward::crop(vec![body_points]);
        let people = PopComponent::inference("eyepop.person", Some(crop));
        let pop = Pop::from(people);

        let sent = serde_json::to_value(PopInput::from(pop)).unwrap();

        let json_form = json!({
            "components": [{
                "type": "inference",
                "ability": "eyepop.person:latest",
                "forward": {
                    "operator": { "type": "crop" },
                    "targets": [{ "type": "inference", "ability": "eyepop.person.2d-body-points:1.0" }]
                }
            }]
        });
        assert_eq!(sent, json_form);
    }
}
