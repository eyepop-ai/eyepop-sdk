---
description: Chain abilities in one run
icon: diagram-project
---

# Composable Pops

A [Pop](../../platform/pop.md) describes what to run. Pass one wherever an ability name goes, as JSON made with `serde_json` (`cargo add serde_json`). The same Pop can be [written with types](#with-types).

```rust
use eyepop::{Client, Photo};
use serde_json::json;

async fn body_points(eyepop: &Client) -> Result<(), eyepop::Error> {
    let pop = json!({
        "components": [{
            "type": "inference",
            "ability": "eyepop.person:latest",
            "forward": {
                "operator": { "type": "crop" },
                "targets": [{ "type": "inference", "ability": "eyepop.person.2d-body-points:latest" }]
            }
        }]
    });

    let result = eyepop.run(pop, Photo::file("photo.jpg")).await?;
    for prediction in &result.predictions {
        for person in prediction.objects.iter().flatten() {
            for group in person.key_points.iter().flatten() {
                for point in group.points.iter().flatten() {
                    if let (Some(x), Some(y)) = (point.x, point.y) {
                        println!("{x} {y}");
                    }
                }
            }
        }
    }
    Ok(())
}
```

This finds each person, crops them and finds the points of their body. The points are in the `key_points` of each person.

## With types

`PopComponent::inference` and `PopForward::crop` write the same Pop without JSON:

```rust
use eyepop::Pop;
use eyepop::protocol::{PopComponent, PopForward};

fn body_points_pop() -> Pop {
    let body_points = PopComponent::inference("eyepop.person.2d-body-points", None);
    let crop_each_person = PopForward::crop(vec![body_points]);
    let people = PopComponent::inference("eyepop.person", Some(crop_each_person));
    Pop {
        components: vec![people],
        defaults: None,
        depth_map: None,
        post_transform: None,
    }
}
```

An ability name without a tag means its `latest`. For any other setting, write the Pop as JSON. `serde_json::from_value` reads that JSON as a typed `Pop`.
