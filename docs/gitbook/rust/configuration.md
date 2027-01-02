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

| Setting        | Environment variable  | Default                      |
| -------------- | --------------------- | ---------------------------- |
| `api_key`      | `EYEPOP_API_KEY`      |                              |
| `jwt`          | `EYEPOP_JWT`          |                              |
| `account_uuid` | `EYEPOP_ACCOUNT_UUID` | the key's account            |
| `pipeline_url` | `EYEPOP_URL`          | `https://pipeline.eyepop.ai` |
| `auth_url`     | `EYEPOP_AUTH_URL`     | `https://compute.eyepop.ai`  |
| `timeout`      |                       | 15 minutes                   |
| `user_agent`   |                       |                              |

The first of `config.jwt`, `config.api_key`, `EYEPOP_JWT` and `EYEPOP_API_KEY` that is set is used. A JWT that already names an account is used as it is, and `account_uuid` has no effect on it.

A `pipeline_url` of your own does not change where the SDK signs in: your key still goes to `auth_url`, and the token it gets back goes to `pipeline_url`. A JWT that names an account goes straight to `pipeline_url`.

The SDK starts no new try once `timeout` has passed. One try takes at most 3 minutes, or `timeout` if that is shorter, not counting a wait in line or the upload of a video. A video that is playing and a livestream are not limited.
