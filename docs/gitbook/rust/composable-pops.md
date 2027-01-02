---
description: Chain abilities in one run
icon: diagram-project
---

# Composable Pops

A [Pop](../../platform/pop.md) describes what to run. Pass one wherever an ability name goes, as JSON made with `serde_json` (`cargo add serde_json`). For a typed `eyepop::Pop`, read the same JSON with `serde_json::from_value`.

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
