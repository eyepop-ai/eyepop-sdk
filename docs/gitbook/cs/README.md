---
description: Run EyePop inference from C# and .NET
icon: microsoft
---

# C# SDK

The EyePop C# SDK runs EyePop inference on photos, videos, and livestreams, in .NET 10, .NET 11 or later.

```shell
dotnet add package EyePop.Sdk
```

## A photo

Set `EYEPOP_API_KEY`, then:

```csharp
using EyePop;
using EyePop.Protocol;

var eyepop = new EyePopClient();
var photo = await File.ReadAllBytesAsync("photo.jpg");

Result result = await eyepop.RunAsync("eyepop.person:latest", photo);
foreach (var prediction in result.Predictions)
    foreach (var found in prediction.Objects!)
        Console.WriteLine($"{found.ClassLabel} {found.Confidence}");
```

Make one `EyePopClient` and share it: it is safe across threads.

The first argument is an ability name or a whole [Pop](composable-pops.md). The second is a photo: a `byte[]`, a `Stream`, or one of `Photo.FromFile`, `Photo.FromUrl`, `Photo.FromAsset` and `Photo.FromGroup`.

Every run gives each answer as a `Result`, the same shape for every source: `Source`, `Predictions` and `ComputeUnits`. `Objects` is always a list, empty when nothing was found.

## Next

* [Running Inference](inference.md): videos, livestreams, many photos, a pipeline to keep, and recordings
* [Composable Pops](composable-pops.md): chain abilities in one run
* [Configuration](configuration.md): the API key

The SDK is open source: [View on GitHub](https://github.com/eyepop-ai/eyepop-sdk/tree/main/cs).
