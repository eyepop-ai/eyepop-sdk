# Use the EyePop C# SDK in your project

After this page you have a .NET console program that sends an image to EyePop and prints the people it finds.

You need the [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0) or later and an EyePop API key from the [dashboard](https://dashboard.eyepop.ai). 4.x is a prerelease, and its API will change.

## Your first prediction

Create a project, add the package and download the sample image, which shows nine people:

```sh
dotnet new console -o hello-eyepop
cd hello-eyepop
dotnet add package EyePop.Sdk --prerelease
curl -LO https://raw.githubusercontent.com/eyepop-ai/eyepop-sdk/main/docs/examples/media/sample.jpg
export EYEPOP_API_KEY=<your key>
```

Replace `Program.cs` with:

```csharp
using System.Collections;
using EyePop;
using EyePop.Protocol;

var environment = Environment.GetEnvironmentVariables().Cast<DictionaryEntry>()
    .ToDictionary(e => (string)e.Key, e => (string)e.Value!);
var config = Config.FromEnvironment(environment);
var pop = new Pop([new InferenceComponent(Ability: "eyepop.person:latest")]);
var image = new Source(new Media.Upload("image/jpeg", UploadContent.FromBytes(File.ReadAllBytes("sample.jpg"))));

try
{
    await using var pipeline = await Pipeline.ConnectAsync(config, pop);
    await using var job = pipeline.SetSource(image);

    await foreach (var prediction in job.Predictions())
    {
        foreach (var obj in prediction.Objects ?? [])
        {
            Console.WriteLine($"{obj.ClassLabel} {obj.Confidence:P0} at ({obj.X:F0}, {obj.Y:F0}), {obj.Width:F0}x{obj.Height:F0}");
        }
    }
}
catch (EyePopException e)
{
    Console.Error.WriteLine($"{e.Kind}: {e.Message}");
}
```

Run it with `dotnet run`. It prints one line per person, such as `person 94% at (21, 227), 216x632`.

## What the code does

- `Config.FromEnvironment` reads `EYEPOP_API_KEY` from the dictionary it is given, here the process environment. The pipeline exchanges the key for a token when it connects; your code never handles the token.
- A `Pop` is what the pipeline runs: here, the `eyepop.person:latest` ability.
- `Pipeline.ConnectAsync` opens the socket and applies the pop. It returns when the pipeline is ready.
- `SetSource` returns a `Job` at once. The server's answer, a refusal included, arrives through the Job.
- `Job.Predictions()` yields one `Prediction` per processed frame, and ends when the source ends.
- `await using` closes the Job and then the Pipeline, even if an exception is thrown.

`X` and `Y` are the top-left corner of the box and `Width` and `Height` its size, all in pixels of the source image. `prediction.Source_width` and `Source_height` give the image size.

## Other sources

- **Video:** upload an MP4 the same way, with `"video/mp4"`. `Predictions()` yields one prediction per frame, with `Timestamp` in nanoseconds, and ends with the video.
- **A public URL:** `new Source(new Media.Url("https://..."))`. The EyePop server fetches it, so it must be reachable from the internet.
- **Large files:** `UploadContent.FromStream(() => File.OpenRead(path), length)` reads the file only when it is sent.

## Errors

An `EyePopException` carries a `Kind`. The SDK throws it only when a retry would fail the same way.

| Kind | Meaning |
|------|---------|
| `InvalidConfig` | The configuration is wrong, such as a missing `EYEPOP_API_KEY`. |
| `ExchangeFailed` | The API key was refused or could not be exchanged for a token. |
| `ConnectionFailed`, `UpgradeRefused` | The pipeline could not be reached or refused the socket. |
| `CommandRejected` | The server refused the pop or the source, such as a URL it could not fetch. |
| `Closed` | The pipeline was already closed. |

## Two rules for real programs

- Read every Job you open. The socket is read only while a Job is read, so a Job nobody reads holds up the others.
- A Job has one reader. Call either `Predictions()` or `Messages()`, once.

The `Pipeline` reconnects on its own when the socket fails. It tells each open Job through `reconnecting` and `reconnected` messages, which `Job.Messages()` delivers.

## C# names

- `Config.FromEnvironment(map)` reads only the map it is given, never the process environment. A `ConfigArgs` passed with it wins over the map.
- The failure is `EyePopException` with a `Kind`. The public message union is `JobMessage`, `Environment` is `EyePopEnvironment`, and a source is `Source(Media, options)` where `Media` is `Url`, `Asset`, `Upload` or `Group`.
- `Pipeline.ConnectAsync(config, pop, ct)`, `SetPopAsync`, `GetGraphAsync`, `PingAsync` and `CloseAsync` take a `CancellationToken`. `SetSource` and `Job.Cancel()` are synchronous, and `Status()` returns a `PipelineStatus`.
- `Job.Messages()` and `Job.Predictions()` are `IAsyncEnumerable`; a second call throws `InvalidOperationException`.
- `Pipeline` and `Job` are `IAsyncDisposable`: disposing a Pipeline is `close()`, disposing a Job is `cancel()`.

## Go further

- [Examples](../examples/README.md): runnable scenarios, such as key points and captions.
- [SDK interface](../sdk-interface.md): every type and rule, including sources, `Pop`, errors, reconnects and backpressure.
- [`cs/README.md`](../../cs/README.md): the package readme that NuGet shows.
