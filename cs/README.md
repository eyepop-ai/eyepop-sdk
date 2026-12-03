# EyePop.Sdk

.NET client for the EyePop pipeline API.

> **Pre-release.** 4.x is in development and its API will change.

```
dotnet add package EyePop.Sdk --prerelease
```

```csharp
using EyePop;
using EyePop.Protocol;

var environment = Environment.GetEnvironmentVariables()
    .Cast<System.Collections.DictionaryEntry>()
    .ToDictionary(e => (string)e.Key, e => (string)e.Value!);
var config = Config.FromEnvironment(environment); // reads EYEPOP_API_KEY
var pop = new Pop([new InferenceComponent(Ability: "eyepop.person:latest")]);

await using var pipeline = await Pipeline.ConnectAsync(config, pop);
await using var job = pipeline.SetSource(new Source(new Media.Url("https://example.com/photo.jpg")));
await foreach (var prediction in job.Predictions())
{
    Console.WriteLine($"{prediction.Objects?.Count ?? 0} objects");
}
await pipeline.CloseAsync();
```

See the [C# guide](https://github.com/eyepop-ai/eyepop-sdk/blob/main/docs/cs/README.md) to get started.

Source and issues: https://github.com/eyepop-ai/eyepop-sdk
