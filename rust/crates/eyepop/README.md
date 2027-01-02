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

The first argument is an ability name, a model that EyePop runs, or a whole Pop, which chains several. A name in a `String` is passed as `name.as_str()`. The second is what to look at. For one photo that is a `Vec<u8>`, `Bytes`, or `Photo::file`, `Photo::url`, `Photo::asset` (an image in an EyePop dataset) or `Photo::group`. A group needs an ability that takes several images, such as `eyepop.vlm.image`.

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

Awaited results are in the order of the list. A stream gives them as they finish. `result.index` is the place of the photo, video or livestream in the list, also when it failed, so it tells apart photos made from bytes. For a photo from a file or an address, `result.source` has its path or address. A photo that failed has its `error` on its `Result`, and does not affect the others. A failure that no photo could get past, such as a refused API key, fails the whole list if nothing in it has a result without an error yet. Otherwise the photo that met it has that `error`, what is running goes on, and a photo not yet sent gets the same `error` without being sent.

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

A livestream is an `rtsp`, `rtsps`, `rtmp` or `rtmps` address. For an `https` stream, set `options.live = Some(true)` on a `Media::url`.

A run starts when you first read it. A livestream plays until you drop the run, EyePop ends it or it fails for good. **While you hold the run it keeps playing and costing, even if you stop reading.** `timeout` does not limit it.

Compute units measure the work EyePop did. Each `Result` here holds one prediction and the total so far, so do not add them up. `end.compute_units` is the run's total.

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

A pipeline has the same `run`, with its Pop already set. `connect` opens no connection by itself. Keep the pipeline as long as its runs: one first read after the pipeline was dropped fails with `ErrorCode::PipelineClosed`. Dropping it stops every run of the pipeline. A run cut short this way ends with reason `Stopped`, and awaiting it fails with `ErrorCode::Stopped`. To keep the results of the photos of a list that had finished, read the run as a stream.

## Errors

Every failure is an `eyepop::Error` with a `code` and a `message`. When EyePop is busy or the network drops, the SDK tries again by itself: a photo, the start of a video, a livestream and a recording read. A video that fails while it plays is not run again.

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

`timeout`, 15 minutes by default, is how long the SDK keeps trying. Make one `Client` and share it: a clone is cheap and safe to use from any task.

All settings, cameras, recordings, Pops and more: [docs.eyepop.ai/sdks/rust](https://docs.eyepop.ai/sdks/rust).
