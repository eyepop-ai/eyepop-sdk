---
description: Chain abilities in one run
icon: diagram-project
---

# Composable Pops

A [Pop](../../platform/pop.md) describes what to run. Pass one wherever an ability name goes, as JSON made with `serde_json` (`cargo add serde_json`) or as an `eyepop::Pop`:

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
    println!("{}", result.predictions.len());
    Ok(())
}
```

This finds each person, crops them and finds the points of their body.
