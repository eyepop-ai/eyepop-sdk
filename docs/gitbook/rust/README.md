---
description: Run EyePop inference from Rust
icon: rust
---

# Rust SDK

The EyePop Rust SDK runs EyePop inference on photos, videos, and livestreams, in Rust 1.100 or later, on [Tokio](https://tokio.rs).

```shell
cargo add eyepop futures-util
cargo add tokio --features macros,rt-multi-thread,fs,io-util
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

Make one `Client` and share it: a clone is cheap and safe to use from any task.

The first argument is an ability name, a model that EyePop runs, or a whole [Pop](composable-pops.md), which chains several. A name in a `String` is passed as `name.as_str()`. For one photo the second is a `Vec<u8>`, `Bytes`, or one of `Photo::file`, `Photo::url`, `Photo::asset` (an image in an EyePop dataset) and `Photo::group`. A group needs an ability that takes several images, such as `eyepop.vlm.image`.

Every run gives each answer as a `Result`, the same shape for every source: `source`, `predictions` and `compute_units`, the measure of the work EyePop did. On a photo that is the photo's total. A prediction always has its `objects`, empty when nothing was found. Its type is an `Option`, so the examples use `.iter().flatten()`. `predictions_json` holds the predictions as EyePop sent them.

## Next

* [Running Inference](inference.md): videos, livestreams, many photos, a pipeline to keep, and recordings
* [Composable Pops](composable-pops.md): chain abilities in one run
* [Configuration](configuration.md): the API key

The SDK is open source: [View on GitHub](https://github.com/eyepop-ai/eyepop-sdk/tree/main/rust).
