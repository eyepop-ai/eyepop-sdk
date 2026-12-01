# Use the EyePop C# SDK in your project

After this page you have a .NET console program that opens a pipeline, sends it an image and prints what it finds.

You need .NET 8 or later and an EyePop API key. 4.x is a prerelease, and its API will change.

## Install

```
dotnet add package EyePop.Sdk --prerelease
```

## Authenticate

Set `EYEPOP_API_KEY` to your API key. `Config.FromEnvironment` reads it and exchanges it for a token when the pipeline connects. Your code never handles the token.

```
export EYEPOP_API_KEY=<your key>
```

`Config.FromEnvironment` reads only the dictionary you give it, so the example below passes in the process environment. The other variables it understands (`EYEPOP_ENV`, `EYEPOP_URL`, `EYEPOP_AUTH_URL`, `EYEPOP_ACCOUNT_UUID`) are listed under `configFromEnvironment` in [`docs/sdk-interface.md`](../sdk-interface.md).

## Open a pipeline and read results

```csharp
using System.Collections;
using EyePop;
using EyePop.Protocol;

var variables = Environment.GetEnvironmentVariables()
    .Cast<DictionaryEntry>()
    .ToDictionary(e => (string)e.Key, e => (string)e.Value!);
var config = Config.FromEnvironment(variables);

// A pop is the model you run: here, the person ability.
var pop = new Pop(new PopComponent[] { new InferenceComponent(Ability: "eyepop.person:latest") });

try
{
    await using var pipeline = await Pipeline.ConnectAsync(config, pop);
    await using var job = pipeline.SetSource(new Source(new Media.Url("https://example.com/photo.jpg")));

    await foreach (var prediction in job.Predictions())
    {
        foreach (var obj in prediction.Objects ?? [])
        {
            Console.WriteLine($"{obj.ClassLabel} {obj.Confidence:P0} at ({obj.X}, {obj.Y})");
        }
    }
}
catch (EyePopException e)
{
    Console.Error.WriteLine($"{e.Kind}: {e.Message}");
}
```

What happens:

- `Pipeline.ConnectAsync` exchanges the key, opens the socket and applies the pop. It returns when the pipeline is ready.
- `SetSource` returns a `Job` at once. The server's answer, a refusal included, arrives through the Job.
- `Job.Predictions()` yields one `Prediction` per processed frame. The loop ends when the source ends.
- `await using` closes the Job and then the Pipeline, even if an exception is thrown.
- An `EyePopException` carries a `Kind` such as `InvalidConfig`, `ExchangeFailed` or `ConnectionFailed`. The SDK throws it only when a retry would fail the same way.

Two rules matter in real programs:

- Read every Job you open. The socket is read only while a Job is read, so a Job nobody reads holds up the others.
- A Job has one reader. Call either `Predictions()` or `Messages()`, once.

The `Pipeline` reconnects on its own when the socket fails. It tells each open Job through `reconnecting` and `reconnected` messages, which `Job.Messages()` delivers.

## C# names

- The failure is `EyePopException` with a `Kind`. The public message union is `JobMessage`, `Environment` is `EyePopEnvironment`, and a source is `Source(Media, options)` where `Media` is `Url`, `Asset`, `Upload` or `Group`.
- `Pipeline.ConnectAsync(config, pop, ct)`, `SetPopAsync`, `GetGraphAsync`, `PingAsync` and `CloseAsync` take a `CancellationToken`. `SetSource` and `Job.Cancel()` are synchronous, and `Status()` returns a `PipelineStatus`.
- `Job.Messages()` and `Job.Predictions()` are `IAsyncEnumerable`; a second call throws `InvalidOperationException`.
- `Pipeline` and `Job` are `IAsyncDisposable`: disposing a Pipeline is `close()`, disposing a Job is `cancel()`.

## Go further

- [`cs/README.md`](../../cs/README.md): the package readme that NuGet shows.
- [SDK interface](../sdk-interface.md): every type and rule, including sources, uploads, `Pop`, errors, reconnects and backpressure.
- [Examples](../examples/README.md): runnable scenarios, starting with C#.
