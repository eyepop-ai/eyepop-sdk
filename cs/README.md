# EyePop C# SDK

Run EyePop inference on photos, videos, and livestreams, in .NET 10, .NET 11 or later.

```sh
dotnet add package EyePop.Sdk
```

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

Videos, livestreams, many photos, Pops, settings and errors: [docs.eyepop.ai/sdks/cs](https://docs.eyepop.ai/sdks/cs).
