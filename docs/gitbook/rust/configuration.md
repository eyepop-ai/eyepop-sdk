---
description: The API key
icon: gear
---

# Configuration

Set `EYEPOP_API_KEY` in your server environment. API keys are secrets: keep them out of client apps and public repositories.

`Config` overrides the environment:

```rust
use eyepop::{Client, Config};

fn client_for(api_key: String) -> Client {
    Client::with_config(Config {
        api_key: Some(api_key),
        ..Config::default()
    })
}
```
