use crate::Pop;
use crate::protocol::PopComponent;

impl From<&str> for Pop {
    /// A Pop that runs one ability, such as `eyepop.person:latest`. An ability named without a
    /// version gets `:latest`.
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
