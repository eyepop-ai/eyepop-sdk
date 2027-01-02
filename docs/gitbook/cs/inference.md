---
description: Videos, livestreams, many photos, pipelines, and recordings
icon: play
---

# Running Inference

## A video or a livestream

Pass a path, such as `"clip.mp4"`, or an address, such as `"rtsp://front-door"` or `"https://example.com/clip.mp4"`, and loop over what happens:

```csharp
await foreach (var runEvent in eyepop.RunStreamingAsync("eyepop.person:latest", "rtsp://front-door", cancellationToken))
{
    switch (runEvent)
    {
        case Result result: Console.WriteLine(result.Predictions.Count); break;
        case Status status: Console.WriteLine(status.State); break;
        case RunEnd end: Console.WriteLine($"{end.Reason} {end.ComputeUnits}"); break;
    }
}
```

The run plays while the loop runs. Leave the loop, or cancel the token, to stop it. A livestream plays until then, and reconnects by itself when the connection drops.

## Many photos

```csharp
IReadOnlyList<Result> results = await eyepop.RunAsync("eyepop.person:latest", [Photo.FromFile("a.jpg"), Photo.FromFile("b.jpg")]);
```

Results come in the same order. A photo that failed has its `Error` on its `Result`, and costs the others nothing.

## A pipeline to keep

```csharp
await using var pipeline = eyepop.Connect("eyepop.person:latest");
Result result = await pipeline.RunAsync(photo);
```

A pipeline has the same `RunAsync` and `RunStreamingAsync`. Disposing it stops every run of the pipeline.

## A recording

Set `MediaCacheSeconds` to record a video or a livestream and keep its last seconds:

```csharp
var camera = Media.FromUrl("rtsp://front-door") with { MediaCacheSeconds = 3600 };
await foreach (var runEvent in eyepop.RunStreamingAsync("eyepop.person:latest", camera, cancellationToken))
{
    if (runEvent is Result result)
        Console.WriteLine(result.MediaId);
}
```

Each `Result` then has a `MediaId`. Read the recording back from a `result`, during the run or later:

```csharp
var recording = eyepop.Recording(result.MediaId!);
var prediction = result.Predictions[0];

var range = await recording.RangeAsync(); // what EyePop holds now

var box = FrameBox.Around(prediction.Objects![0]); // the first person
var frame = await recording.FrameAsync(prediction.Timestamp!.Value, new FrameOptions { Box = box });
await File.WriteAllBytesAsync("person.jpg", frame.Image);

using var clip = await recording.ClipAsync(range.End - 10_000_000_000, range.End); // the last 10 seconds
await using var file = File.Create("clip.mp4");
await clip.Video.CopyToAsync(file);
```

Times are nanoseconds, as the `Timestamp` of a prediction. Leave the `FrameOptions` out for the whole frame. A clip is at most 5 minutes long. A moment that is not recorded yet is tried again for up to 30 seconds. A livestream that reconnects starts a new recording, with a new `MediaId`.

With `Dataset = new Dataset { Uuid = uuid }`, the recording and its predictions are also kept in a dataset, and `recording.DatasetStatusAsync()` says how the upload is doing. A photo can be kept in a dataset this way too, but cannot be read back with `Recording`.

## Errors

Every failure is an `EyePopException` with a `Code` and a `Message`. The known codes are constants in `ErrorCode`. The SDK tries again by itself when EyePop is busy or the network drops.

```csharp
try
{
    await eyepop.RunAsync("eyepop.person:latest", photo);
}
catch (EyePopException error)
{
    Console.Error.WriteLine($"{error.Code} {error.Message}");
}
```

A cancelled token throws `OperationCanceledException`.
