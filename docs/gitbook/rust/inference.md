---
description: Videos, livestreams, many photos, pipelines, and recordings
icon: play
---

# Running Inference

## A video or a livestream

Pass a path, such as `"clip.mp4"`, or an address, such as `"rtsp://front-door"` or `"https://example.com/clip.mp4"`, and read the run as a stream:

```rust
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

## Many photos

```rust
use eyepop::{Client, Photo};

async fn many_photos(eyepop: &Client) -> Result<(), eyepop::Error> {
    let photos = vec![Photo::file("a.jpg"), Photo::file("b.jpg")];
    let results = eyepop.run("eyepop.person:latest", photos).await?;
    println!("{}", results.len());
    Ok(())
}
```

Results come in the same order. A photo that failed has its `error` on its `Result`, and costs the others nothing. A failure that no photo could get past, such as a refused API key, fails the whole list. Awaiting it then gives only the error, but a run read as a stream has already given the results that had finished. Use `Photo::file` for each path: a list of plain strings is a list of videos or livestreams.

## A pipeline to keep

```rust
use eyepop::{Client, Photo};

async fn one_photo(eyepop: &Client) -> Result<(), eyepop::Error> {
    let pipeline = eyepop.connect("eyepop.person:latest");
    let result = pipeline.run(Photo::file("photo.jpg")).await?;
    println!("{}", result.predictions.len());
    Ok(())
}
```

A pipeline has the same `run`. Dropping it stops every run of the pipeline. A run cut short this way ends with reason `Stopped`, and awaiting it fails with `ErrorCode::Stopped`. To keep the results of the photos of a list that had finished, read the run as a stream.

## A recording

Set `media_cache_seconds` to record a video or a livestream and keep its last seconds:

```rust
use eyepop::{Client, Media, RunEvent};
use futures_util::StreamExt;

async fn record(eyepop: &Client) -> Result<(), eyepop::Error> {
    let mut camera = Media::url("rtsp://front-door");
    camera.options.media_cache_seconds = Some(3600);

    let mut run = eyepop.run("eyepop.person:latest", camera);
    while let Some(event) = run.next().await {
        if let RunEvent::Result(result) = event? {
            println!("{:?}", result.media_id);
        }
    }
    Ok(())
}
```

Each `Result` then has a `media_id`. Read the recording back from a `result`, during the run or later:

```rust
use eyepop::{Client, FrameBox, FrameOptions};
use tokio::fs::File;

async fn read_back(
    eyepop: &Client,
    result: &eyepop::Result,
) -> Result<(), Box<dyn std::error::Error>> {
    let Some(media_id) = &result.media_id else {
        return Ok(());
    };
    let recording = eyepop.recording(media_id);
    let range = recording.range().await?; // what EyePop holds now

    let prediction = &result.predictions[0];
    let person = prediction.objects.iter().flatten().next();
    if let (Some(timestamp), Some(person)) = (prediction.timestamp, person) {
        let options = FrameOptions {
            bbox: Some(FrameBox::around(person)?),
            ..FrameOptions::default()
        };
        let frame = recording.frame(timestamp, options).await?; // a JPEG
        tokio::fs::write("person.jpg", frame.image).await?;
    }

    let last_ten_seconds = range.end - 10_000_000_000;
    let mut clip = recording.clip(last_ten_seconds, range.end).await?; // an MP4
    let mut file = File::create("clip.mp4").await?;
    tokio::io::copy(&mut clip.video, &mut file).await?;
    Ok(())
}
```

Times are nanoseconds, as the `timestamp` of a prediction. Use `FrameOptions::default()` for the whole frame. A clip is at most 5 minutes long. A moment that is not recorded yet is tried again for up to 30 seconds. A livestream that reconnects starts a new recording, with a new `media_id`.

With `options.dataset` set to a `protocol::Dataset`, the recording and its predictions are also kept in a dataset, and `recording.dataset_status()` says how the upload is doing. A photo can be kept in a dataset this way too, but cannot be read back with `recording`.

## Errors

Every failure is an `eyepop::Error` with a `code` and a `message`. The known codes are variants of `ErrorCode`. The SDK tries again by itself when EyePop is busy or the network drops.

```rust
use eyepop::{Client, Photo};

async fn with_errors(eyepop: &Client) {
    let photo = Photo::file("photo.jpg");
    if let Err(error) = eyepop.run("eyepop.person:latest", photo).await {
        eprintln!("{} {}", error.code, error.message);
    }
}
```
