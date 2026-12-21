# EyePop C# SDK (Public Beta)

The C# SDK connects your .NET application to the EyePop pipeline API, which runs vision abilities on images and video and streams back predictions. This guide starts a console app from nothing, then adds the SDK to an ASP.NET Core app.

You need the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) or later and an EyePop API key from the [dashboard](https://dashboard.eyepop.ai). The API may change slightly before 4.0.0.

## Start a console app

Create a project and add the package:

```sh
dotnet new console -o PeopleCounter
cd PeopleCounter
dotnet add package EyePop.Sdk --prerelease
```

Replace `Program.cs` with:

```csharp
using EyePop;
using EyePop.Protocol;

var path = args.Length > 0 ? args[0] : "photo.jpg";
var config = Config.FromEnvironment(); // reads EYEPOP_API_KEY
var pop = new Pop([new InferenceComponent(Ability: "eyepop.person:latest")]);

await using var pipeline = await Pipeline.ConnectAsync(config, pop);
var source = new Source(new Media.Upload("image/jpeg", UploadContent.FromStream(() => File.OpenRead(path))));
await foreach (var prediction in pipeline.Run(source))
{
    Console.WriteLine($"{prediction.Objects?.Count ?? 0} objects");
}
```

Run it on any JPEG:

```sh
export EYEPOP_API_KEY=<your key>
dotnet run -- path/to/photo.jpg
```

It prints the number of objects it found, here people: `9 objects` for a photo of nine people. Without `EYEPOP_API_KEY`, `Config.FromEnvironment` throws `EyePopException` with kind `InvalidConfig`. `await using` closes the `Pipeline` when the program ends.

## Run the examples

The repository has a runnable example app with more scenarios, such as key points and captions. Clone [the repository](https://github.com/eyepop-ai/eyepop-sdk) and follow [the examples README](https://github.com/eyepop-ai/eyepop-sdk/blob/main/docs/examples/README.md).

## Add it to an ASP.NET Core app

```sh
dotnet add package EyePop.Sdk --prerelease
```

Store the API key where the app already keeps secrets. This guide reads it from the `EyePop:ApiKey` configuration key:

```sh
dotnet user-secrets init
dotnet user-secrets set EyePop:ApiKey <your key>
```

In deployment, set the environment variable `EyePop__ApiKey` instead.

## Connect once at startup

A `Pipeline` is your `Pop` running on EyePop's servers. Connect it once, register it as a singleton, run each source through it, and close it when the app stops. In `Program.cs`:

```csharp
using EyePop;
using EyePop.Protocol;

var builder = WebApplication.CreateBuilder(args);

var config = Config.FromEnvironment(new ConfigArgs(ApiKey: builder.Configuration["EyePop:ApiKey"]));
var pop = new Pop([new InferenceComponent(Ability: "eyepop.person:latest")]);

await using var pipeline = await Pipeline.ConnectAsync(config, pop);
builder.Services.AddSingleton(pipeline);

var app = builder.Build();
// ... map your endpoints
await app.RunAsync();
```

- `Config.FromEnvironment` reads `EYEPOP_API_KEY` from the process environment, and values in the `ConfigArgs` take precedence. It also accepts a dictionary of variables instead of the process environment.
- The SDK exchanges the API key for a token when it connects and refreshes it as needed, so your code never handles the token.
- A `Pop` describes what the pipeline runs. Here it is the `eyepop.person:latest` ability.
- `Config.FromEnvironment` throws `EyePopException` with kind `InvalidConfig` if the configuration is wrong.
- `ConnectAsync` returns once the pipeline is ready, so the app fails at startup rather than on the first request. It throws:
  - `ExchangeFailed` if the key is refused.
  - `UpgradeRefused` if the server refuses the socket.
  - `CommandRejected` if the server refuses the pop.
  - `Closed` if the server closes the socket in a way the SDK does not retry, such as close code 1009.
  - `OperationCanceledException` if its token is cancelled.
- It retries failures a retry can fix, such as an unreachable network, for up to 15 minutes. Then it throws the last failure, normally `ConnectionFailed`.
- `await using` closes the pipeline when `RunAsync` returns.

## Analyze a request

Inject the `Pipeline` into a handler and run each source through it. This endpoint accepts an image in the request body and returns the people found in it:

```csharp
app.MapPost("/people", async (HttpRequest request, Pipeline pipeline, CancellationToken ct) =>
{
    using var body = new MemoryStream();
    await request.Body.CopyToAsync(body, ct);
    var source = new Source(new Media.Upload(request.ContentType!, UploadContent.FromBytes(body.ToArray())));

    var people = new List<object>();
    try
    {
        await foreach (var prediction in pipeline.Run(source).WithCancellation(ct))
        {
            foreach (var obj in prediction.Objects ?? [])
            {
                people.Add(new { obj.Confidence, obj.X, obj.Y, obj.Width, obj.Height });
            }
        }
    }
    catch (EyePopException e)
    {
        return Results.Problem(e.Message, statusCode: StatusCodes.Status502BadGateway);
    }
    return Results.Ok(people);
});
```

Start the app on a known port:

```sh
dotnet run --urls http://localhost:5080
```

Then, from another terminal, send it any JPEG:

```sh
curl -X POST -H "Content-Type: image/jpeg" --data-binary @photo.jpg http://localhost:5080/people
```

- `pipeline.Run(source)` returns a `Run` at once. The server's response, including a refusal, arrives through the Run.
- Iterating a `Run` yields one `Prediction` per processed frame and ends when the source does. For an image that is one prediction. If the source ends with reason `Error`, it throws `EyePopException` with kind `CommandRejected` and `Error` set to `end_error`.
- `ct` is the request's `RequestAborted` token. When the client disconnects, the loop stops, and a loop that stops early cancels its Run.
- `X` and `Y` are the top-left corner of the bounding box, and `Width` and `Height` are its size, all in pixels of the source image. `prediction.SourceWidth` and `SourceHeight` give the size of the image.

Many requests can share the `Pipeline`. Each `pipeline.Run(source)` starts its own Run, and a Run reads only its own results.

## Throughput

A `Pipeline` processes its sources one after another, in the order you run them. Requests that share one `Pipeline` queue behind each other, and a slow image delays the ones after it. For more throughput, connect more `Pipeline` instances and spread requests across them.

A `Pipeline` holds at most 256 open sources. Past that, a new Run waits instead of failing: the Run gets a `Queued` message and starts when there is room. Up to 256 new sources can wait, and `Status().Waiting` counts them. When the waiting list is full, the new Run fails with `CommandRejected` and the error `queue_full`. A finite source that waits 15 minutes with no progress fails the same way (time spent reconnecting counts), while a live source waits without a time bound; `Cancel()` removes a waiting source.

## Other sources

- **Video:** send an MP4 the same way, using `"video/mp4"`. The Run yields one prediction per frame, each with a `Timestamp` in nanoseconds, and ends when the video does.
- **A public URL:** `new Source(new Media.Url("https://..."))`. The EyePop server fetches the URL, so it must be reachable from the internet.
- **Large files:** `UploadContent.FromStream(() => File.OpenRead(path), length)` reads the file only when it is sent.
- **Options:** `new Source(media, new SourceOptions(Fps: "1/1", Live: true))`. `SourceOptions` has `Params`, `Roi`, `Camera`, `Fps` and `Live`. A `Pipeline` holds one live source at a time: a second is refused with `live_source_open`.
- **Cancel:** `run.Cancel()` stops a source. Disposing a `Run`, or stopping its loop early, does the same.
- **Every message:** `run.Messages()` yields every message of the source, not only the predictions. Keep the Run in a variable to use it: `await using var run = pipeline.Run(source);`.

The SDK closes each upload stream once it has read it to the end, if the stream throws, when the `Run` ends or is cancelled, and when a reconnect replaces the socket (the SDK then opens the stream again). It has closed every stream by the time `CloseAsync` returns. Do not change the array you pass to `UploadContent.FromBytes` until the `Run` ends, because the SDK does not copy it.

## Errors

An `EyePopException` carries a `Kind`. The SDK throws it only when retrying would fail the same way.

| Kind | Meaning |
|------|---------|
| `InvalidConfig` | The configuration is wrong, such as a missing `EYEPOP_API_KEY`. |
| `ExchangeFailed` | The API key was refused or could not be exchanged for a token. |
| `ConnectionFailed` | The pipeline could not be reached, or the socket dropped. A `Run` or `ConnectAsync` fails with it only when reconnecting gives up after 15 minutes. |
| `UpgradeRefused` | The pipeline refused the socket. `Status` holds the HTTP status. |
| `CommandRejected` | The server refused the pop or the source, such as a URL it could not fetch, or the source ended with reason `Error`. `Error` holds the code, such as `queue_full`, `live_source_open` or `end_error`. |
| `Closed` | The `Pipeline` was closed, or the server closed the socket in a way the SDK does not retry. `CloseCode` and `Error` hold the close code and reason. |

## Rules for real programs

- Read every Run you open. The SDK reads the socket only while a Run is being read, so an unread Run blocks the others.
- A Run has one reader. Iterate it or call `Messages()`, and only once.

The `Pipeline` reconnects automatically when the socket fails. It notifies each open Run with `Reconnecting` and `Reconnected` messages. If reconnecting fails for 15 minutes, it gives up and the Runs end with the last failure, normally `ConnectionFailed`, but possibly `ExchangeFailed` or `UpgradeRefused` if one of those was being retried.

Iterating a `Run` skips `Queued`, `Reconnecting` and `Reconnected`, and every other message that is not a prediction. Use `Run.Messages()` to see them. `Messages()` delivers an `EndMessage` with reason `Error` as a message instead of throwing.

## The shapes

All types live in the `EyePop` and `EyePop.Protocol` namespaces. Every field in a response type is nullable: the server sends only what the ability produced. Each response record also keeps the server's original JSON in `Raw`.

**What you send** (see [sources and options](https://docs.eyepop.ai/platform/sources-and-options))

- `Config`: from `Config.FromEnvironment(ConfigArgs?)`. `ConfigArgs` holds `ApiKey`, `PipelineUrl`, `AuthUrl` and `AccountUuid`, all optional.
- `Pop(Components, ...)`: what the pipeline runs. `Components` is a list of `InferenceComponent(Ability, Params, ...)`. Build one in code, or read it from JSON with `Pop.FromJson`. The [examples](https://github.com/eyepop-ai/eyepop-sdk/blob/main/docs/examples/README.md) use JSON for pops that chain abilities.
- `Source(Media, SourceOptions?)`: what to process. `Media` is one of:
  - `Media.Upload(contentType, UploadContent)`: bytes you send. `UploadContent.FromBytes` or `UploadContent.FromStream`.
  - `Media.Url(address)`: a URL the EyePop server can reach.
  - `Media.Asset(assetUuid)`: an asset EyePop already holds.
  - `Media.Group(...)`: several members the ability sees together.
- `SourceOptions(Params, Roi, Camera, Fps, Live)`: per-source settings.

**What you get back** (see [the response format](https://docs.eyepop.ai/platform/response-format))

- `Prediction`: one processed frame. It has `Objects`, `Classes`, `Texts`, `KeyPoints`, `Meshes`, `Depth` and `Tokens`, plus `SourceWidth`, `SourceHeight`, `Timestamp` and `SourceId`.
- `PredictedObject`: `ClassLabel`, `Confidence`, and the box as `X`, `Y`, `Width`, `Height`. It can hold nested `Objects`, `Classes`, `Texts`, `KeyPoints` and `Meshes`, so a pop that crops a person and finds joints returns the joints inside that person.
- `PredictedClass(ClassLabel, Confidence)`, `PredictedText(Text, Confidence)` and `PredictedKeyPoints(Points, Confidence)`: the other result kinds.
- `RunMessage`: what `Run.Messages()` yields. The kinds are `PredictionMessage`, `StartMessage`, `EndMessage`, `UsageMessage`, `DroppedMessage`, `Queued`, `Reconnecting` and `Reconnected`. `EndMessage` carries `Reason`: `Eos`, `Error`, `Preempted` or `Stopped`.

## Using a `Pipeline` and a `Run`

- `Pipeline.ConnectAsync(config, pop, ct)`, `SetPopAsync`, `GetGraphAsync`, `PingAsync` and `CloseAsync` take a `CancellationToken`. `Run` and `Run.Cancel()` are synchronous.
- `Status()` returns a `PipelineStatus` with `Id`, `State`, `Reconnects`, `Waiting`, `LastError`, `Malformed` and `LastMalformed`.
- A `Run` is an `IAsyncEnumerable<Prediction>`. `Run.Messages()` returns an `IAsyncEnumerable<RunMessage>`. A second reader throws `InvalidOperationException`.
- `Pipeline` and `Run` are `IAsyncDisposable`. Disposing a `Pipeline` is `CloseAsync()`, and disposing a `Run` is `Cancel()`.

Source and issues: https://github.com/eyepop-ai/eyepop-sdk
