---
description: Videos, livestreams, many photos, pipelines, and recordings
icon: play
---

# Running Inference

## A video or a livestream

A plain string or path is always a video or a livestream, even `"photo.jpg"`, so it cannot be awaited: `eyepop.run(pop, "photo.jpg").await` does not compile, and the compiler says that `Run` is not a future. For a photo, pass `Photo::file("photo.jpg")` or `Photo::url(address)`.

For a video or a livestream, pass a path, such as `"clip.mp4"`, or an address, such as `"rtsp://front-door"` or `"https://example.com/clip.mp4"`, and read the run as a stream:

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

A livestream is an `rtsp`, `rtsps`, `rtmp` or `rtmps` address. For an `https` stream, say so with `options.live`:

```rust
use eyepop::Media;

fn https_camera() -> Media {
    let mut camera = Media::url("https://example.com/camera");
    camera.options.live = Some(true);
    camera
}
```

A run starts when you first read it. Drop it to stop it: leaving the loop is not enough while you still hold the run. A livestream plays until then, until EyePop ends it or until it fails for good, and reconnects by itself when the connection drops. **While you hold the run it keeps playing and costing, even if you stop reading.** `timeout` does not limit it.

Each `Result` of a video or a livestream holds one prediction, and the compute units so far. Do not add them up: `end.compute_units` is the run's total.

If you read a livestream too slowly, EyePop leaves out predictions and says so with a `Status` of state `StatusState::Dropped`. Set `options.fps`, such as `"1/2"` for one frame every two seconds, to process fewer frames.

## Several cameras

A list runs each video or livestream on its own connection. One that fails gives a `Result` with its `error`, and does not affect the others. A failure that none could get past, such as a refused API key, fails the whole run if nothing in the list has a result without an error yet. Otherwise only the one that met it fails, and the others go on.

```rust
use eyepop::{Client, RunEvent, Source};
use futures_util::StreamExt;

async fn two_cameras(eyepop: &Client) -> Result<(), eyepop::Error> {
    let cameras = vec!["rtsp://front-door", "rtsp://back-door"];
    let mut run = eyepop.run("eyepop.person:latest", cameras);
    while let Some(event) = run.next().await {
        let RunEvent::Result(result) = event? else {
            continue;
        };
        let address = match &result.source {
            Source::Media(media) => media.address(),
            _ => None,
        };
        let camera = address.unwrap_or_default();
        match &result.error {
            Some(error) => eprintln!("{camera}: {error}"),
            None => println!("{camera}: {}", result.predictions.len()),
        }
    }
    Ok(())
}
```

`address()` is the address as you wrote it, with any password in it, so take care what you log.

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

Awaited results are in the order of the list. A stream gives them as they finish. `result.index` is the place of the photo, video or livestream in the list, also when it failed, so it tells apart photos made from bytes. For a photo from a file or an address, `result.source` has its path or address. A photo that failed has its `error` on its `Result`, and does not affect the others. A failure that no photo could get past, such as a refused API key, fails the whole list if nothing in it has a result without an error yet. Otherwise the photo that met it has that `error`, what is running goes on, and a photo not yet sent gets the same `error` without being sent. Use `Photo::file` for each path: a list of plain strings is a list of videos or livestreams, and each one opens a connection of its own.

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

A pipeline has the same `run`. `connect` opens no connection by itself. Keep the pipeline as long as its runs: one first read after the pipeline was dropped fails with `ErrorCode::PipelineClosed`. Dropping it stops every run of the pipeline. A run cut short this way ends with reason `Stopped`, and awaiting it fails with `ErrorCode::Stopped`. To keep the results of the photos of a list that had finished, read the run as a stream.

## A recording

Set `media_cache_seconds` to record a video or a livestream and keep its last seconds. Each `Result` then has a `media_id`, which reads the recording back, during the run or later:

```rust
use eyepop::{Client, FrameBox, FrameOptions, Media, RunEvent};
use futures_util::StreamExt;
use tokio::fs::File;

type AnyError = Box<dyn std::error::Error>;

async fn record(eyepop: &Client) -> Result<(), AnyError> {
    let mut camera = Media::url("rtsp://front-door");
    camera.options.media_cache_seconds = Some(3600);

    let mut run = eyepop.run("eyepop.person:latest", camera);
    while let Some(event) = run.next().await {
        if let RunEvent::Result(result) = event? {
            return read_back(eyepop, &result).await;
        }
    }
    Ok(())
}

async fn read_back(eyepop: &Client, result: &eyepop::Result) -> Result<(), AnyError> {
    let Some(media_id) = &result.media_id else {
        return Ok(());
    };
    let recording = eyepop.recording(media_id);

    if let Some(prediction) = result.predictions.first()
        && let Some(timestamp) = prediction.timestamp
        && let Some(person) = prediction.objects.iter().flatten().next()
    {
        let options = FrameOptions {
            bbox: Some(FrameBox::around(person)?),
            ..FrameOptions::default()
        };
        let frame = recording.frame(timestamp, options).await?; // a JPEG
        tokio::fs::write("person.jpg", frame.image).await?;
    }

    let range = recording.range().await?; // what EyePop holds now
    let ten_seconds_ago = range.end - 10_000_000_000;
    let start = range.start.max(ten_seconds_ago);
    let mut clip = recording.clip(start, range.end).await?; // an MP4
    let mut file = File::create("clip.mp4").await?;
    tokio::io::copy(&mut clip.video, &mut file).await?;
    Ok(())
}
```

Here the run stops once the recording is read back. An app that keeps playing reads back in a task of its own, so that it goes on reading the run.

Each frame and clip you read back costs compute units: its `compute_units` says how many. Times are nanoseconds, as the `timestamp` of a prediction. Use `FrameOptions::default()` for the whole frame. A clip is at most 5 minutes long. A moment that is not recorded yet is tried again for up to 30 seconds. If the connection breaks while a clip is read, you get an `io::Error`. A livestream that reconnects starts a new recording, with a new `media_id`.

Setting `options.dataset` to an `eyepop::protocol::Dataset` records too, and keeps the recording and its predictions in a dataset. It records 3600 seconds, unless `media_cache_seconds` says otherwise, which then must be at least 600. `recording.dataset_status()` says how the upload is doing. A photo can be kept in a dataset this way too, but cannot be read back with `recording`.

## Errors

Every failure is an `eyepop::Error` with a `code` and a `message`. The known codes are variants of `ErrorCode`. When EyePop is busy or the network drops, the SDK tries again by itself: a photo, the start of a video, a livestream and a recording read. A video that fails while it plays is not run again, and neither is a `Media::reader` that has given bytes.

```rust
use eyepop::{Client, Photo};

async fn with_errors(eyepop: &Client) {
    let photo = Photo::file("photo.jpg");
    if let Err(error) = eyepop.run("eyepop.person:latest", photo).await {
        eprintln!("{} {}", error.code, error.message);
    }
}
```
