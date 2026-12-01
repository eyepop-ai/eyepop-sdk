# EyePop.Sdk

.NET client for the EyePop pipeline API.

> **Pre-release.** 4.x is in development and its API will change.

```
dotnet add package EyePop.Sdk --prerelease
```

## Use

Set `EYEPOP_API_KEY` to your API key, then:

```csharp
using System.Collections;
using EyePop;
using EyePop.Protocol;

var environment = Environment.GetEnvironmentVariables().Cast<DictionaryEntry>()
    .ToDictionary(e => (string)e.Key, e => (string)e.Value!);
var config = Config.FromEnvironment(environment);
var pop = new Pop([new InferenceComponent(Ability: "eyepop.person:latest")]);
var image = new Source(new Media.Upload("image/jpeg", UploadContent.FromBytes(File.ReadAllBytes("sample.jpg"))));

await using var pipeline = await Pipeline.ConnectAsync(config, pop);
await using var job = pipeline.SetSource(image);

await foreach (var prediction in job.Predictions())
{
    foreach (var obj in prediction.Objects ?? [])
    {
        Console.WriteLine($"{obj.ClassLabel} {obj.Confidence:P0} at ({obj.X:F0}, {obj.Y:F0})");
    }
}
```

`Pipeline` reconnects on its own when the socket fails. Read every `Job` you open, because the socket is read only while a `Job` is read.

Guide, with a sample image, video and errors: https://github.com/eyepop-ai/eyepop-sdk/blob/main/docs/cs/README.md

Source and issues: https://github.com/eyepop-ai/eyepop-sdk
