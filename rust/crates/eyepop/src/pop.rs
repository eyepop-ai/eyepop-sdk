use serde::Serialize;
use serde_json::Value;

use crate::Pop;
use crate::protocol::PopComponent;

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
        let tagged_ability = if ability.contains(':') {
            ability.to_owned()
        } else {
            format!("{ability}:latest")
        };
        let inference = inference_of(tagged_ability);
        Self {
            components: vec![inference],
            defaults: None,
            depth_map: None,
            post_transform: None,
        }
    }
}

fn inference_of(ability: String) -> PopComponent {
    PopComponent::Inference {
        ability: Some(ability),
        ability_uuid: None,
        category_name: None,
        classes: None,
        confidence_threshold: None,
        forward: None,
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
