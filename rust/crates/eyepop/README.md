# EyePop Rust SDK

Find things in photos, videos and livestreams, in Rust 1.100 or later, on [Tokio](https://tokio.rs).

## Install

```sh
cargo add eyepop futures-util
cargo add tokio --features macros,rt-multi-thread
```

## A photo

Set `EYEPOP_API_KEY`, then:

```rust,no_run
use eyepop::{Client, Photo};

#[tokio::main]
async fn main() -> Result<(), eyepop::Error> {
    let eyepop = Client::new();
    let photo = Photo::file("photo.jpg");

    let result = eyepop.run("eyepop.person:latest", photo).await?;
    for prediction in &result.predictions {
        for found in prediction.objects.iter().flatten() {
            if let (Some(label), Some(confidence)) = (&found.class_label, found.confidence) {
                println!("{label} {confidence}");
            }
        }
    }
    Ok(())
}
```

The first argument is an ability name or a whole Pop. The second is what to look at. For one photo that is a `Vec<u8>`, `Bytes`, or `Photo::file`, `Photo::url`, `Photo::asset` or `Photo::group`. A group needs an ability that takes several images, such as `eyepop.vlm.image`.

## Many photos

```rust,no_run
use eyepop::{Client, Photo};

async fn many_photos(eyepop: &Client) -> Result<(), eyepop::Error> {
    let photos = vec![Photo::file("a.jpg"), Photo::file("b.jpg")];

    let results = eyepop.run("eyepop.person:latest", photos).await?;
    for result in results {
        match result.error {
            Some(error) => eprintln!("{error}"),
            None => println!("{}", result.predictions.len()),
        }
    }
    Ok(())
}
```

Results come in the same order. A photo that failed has its `error` on its `Result`, and costs the others nothing. A failure that no photo could get past, such as a refused API key, fails the whole list. Awaiting it then gives only the error, but a run read as a stream has already given the results that had finished.

## A video or a livestream

A plain string or path is a video or a livestream, even `"photo.jpg"`. It cannot be awaited. Read it as a stream:

```rust,no_run
use eyepop::{Client, RunEvent};
use futures_util::StreamExt;

async fn livestream(eyepop: &Client) -> Result<(), eyepop::Error> {
    let mut run = eyepop.run("eyepop.person:latest", "rtsp://front-door");
    while let Some(event) = run.next().await {
        match event? {
            RunEvent::Result(result) => println!("{}", result.predictions.len()),
            RunEvent::Status(status) => println!("{}", status.state),
            RunEvent::End(end) => println!("{:?} {}", end.reason, end.compute_units),
        }
    }
    Ok(())
}
```

A run starts when you first read it. Drop it to stop it: leaving the loop is not enough while you still hold the run. A livestream plays until then, and reconnects by itself when the connection drops.

## A pipeline to keep

```rust,no_run
use eyepop::{Client, Photo};

async fn two_photos(eyepop: &Client) -> Result<(), eyepop::Error> {
    let pipeline = eyepop.connect("eyepop.person:latest");

    let first = pipeline.run(Photo::file("a.jpg")).await?;
    let second = pipeline.run(Photo::file("b.jpg")).await?;
    println!("{} {}", first.predictions.len(), second.predictions.len());
    Ok(())
}
```

A pipeline has the same `run`, with its Pop already set. Dropping it stops every run of the pipeline. A run cut short this way ends with reason `Stopped`, and awaiting it fails with `ErrorCode::Stopped`. To keep the results of the photos of a list that had finished, read the run as a stream.

## Errors

Every failure is an `eyepop::Error` with a `code` and a `message`. The SDK tries again by itself when EyePop is busy or the network drops.

```rust,no_run
use eyepop::{Client, ErrorCode, Photo};

async fn with_errors(eyepop: &Client) {
    let photo = Photo::file("photo.jpg");
    match eyepop.run("eyepop.person:latest", photo).await {
        Ok(result) => println!("{}", result.predictions.len()),
        Err(error) if error.code == ErrorCode::Unauthorized => eprintln!("Check the API key."),
        Err(error) => eprintln!("{} {}", error.code, error.message),
    }
}
```

## Settings

`Client::new()` reads the environment. `Client::with_config` overrides it:

```rust,no_run
use std::time::Duration;

use eyepop::{Client, Config};

fn client_for(api_key: String) -> Client {
    Client::with_config(Config {
        api_key: Some(api_key),
        timeout: Some(Duration::from_secs(60)),
        ..Config::default()
    })
}
```

| Setting        | Environment variable  | Default                          |
| -------------- | --------------------- | -------------------------------- |
| `api_key`      | `EYEPOP_API_KEY`      |                                  |
| `jwt`          | `EYEPOP_JWT`          |                                  |
| `account_uuid` | `EYEPOP_ACCOUNT_UUID` | the key's account                |
| `pipeline_url` | `EYEPOP_URL`          | `https://pipeline.eyepop.ai`     |
| `auth_url`     | `EYEPOP_AUTH_URL`     | picked from `pipeline_url`       |
| `timeout`      |                       | 15 minutes of trying             |
| `user_agent`   |                       |                                  |

The first of `config.jwt`, `config.api_key`, `EYEPOP_JWT` and `EYEPOP_API_KEY` that is set is used.

Make one `Client` and share it: a clone is cheap and safe to use from any task.

Videos, recordings, Pops and more: [docs.eyepop.ai/sdks/rust](https://docs.eyepop.ai/sdks/rust).
