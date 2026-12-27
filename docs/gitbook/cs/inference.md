---
description: Videos, livestreams, many photos, and pipelines
icon: play
---

# Running Inference

### A video or a livestream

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

### Many photos

```csharp
IReadOnlyList<Result> results = await eyepop.RunAsync("eyepop.person:latest", [Photo.FromFile("a.jpg"), Photo.FromFile("b.jpg")]);
```

Results come in the same order. A photo that failed has its `Error` on its `Result`, and costs the others nothing.

### A pipeline to keep

```csharp
await using var pipeline = eyepop.Connect("eyepop.person:latest");
Result result = await pipeline.RunAsync(photo);
```

A pipeline has the same `RunAsync` and `RunStreamingAsync`. Disposing it stops every run of the pipeline.

### Errors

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
