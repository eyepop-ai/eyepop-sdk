# EyePop C# SDK

The C# SDK connects your .NET application to the EyePop pipeline API, which runs vision abilities on images and video and streams back predictions. This guide adds it to an existing ASP.NET Core app.

You need the [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0) or later and an EyePop API key from the [dashboard](https://dashboard.eyepop.ai). 4.x is a prerelease, and its API will change.

## Add the package

```sh
dotnet add package EyePop.Sdk --prerelease
```

Store the API key where the app already keeps secrets. This guide reads it from the `EyePop:ApiKey` configuration key:

```sh
dotnet user-secrets set EyePop:ApiKey <your key>
```

In deployment, set the environment variable `EyePop__ApiKey` instead.

## Connect once at startup

A `Pipeline` is one long-lived connection that serves many requests. Connect it once, register it as a singleton, and close it when the app stops. In `Program.cs`:

```csharp
using EyePop;
using EyePop.Protocol;

var builder = WebApplication.CreateBuilder(args);

var config = Config.FromEnvironment(
    new Dictionary<string, string>(),
    new ConfigArgs(ApiKey: builder.Configuration["EyePop:ApiKey"]));
var pop = new Pop([new InferenceComponent(Ability: "eyepop.person:latest")]);

await using var pipeline = await Pipeline.ConnectAsync(config, pop);
builder.Services.AddSingleton(pipeline);

var app = builder.Build();
// ... map your endpoints
await app.RunAsync();
```

- `Config.FromEnvironment` reads only the dictionary you give it, never the process environment, and values in the `ConfigArgs` take precedence. To use the `EYEPOP_API_KEY` environment variable instead, pass the process environment as the dictionary.
- For a pipeline other than production, set both `EYEPOP_URL` and `EYEPOP_AUTH_URL`, or pass `PipelineUrl` and `AuthUrl` in the `ConfigArgs`. `EYEPOP_ENV=local` uses a pipeline at `http://127.0.0.1:9002` that needs no API key. `EYEPOP_ACCOUNT_UUID`, or `AccountUuid` in the `ConfigArgs`, sets the account the token is issued for.
- The SDK exchanges the API key for a token when it connects and refreshes it as needed, so your code never handles the token.
- A `Pop` describes what the pipeline runs. Here it is the `eyepop.person:latest` ability.
- `ConnectAsync` returns once the pipeline is ready. It throws `EyePopException` if the configuration is wrong or the key is refused, so the app fails at startup rather than on the first request.
- `await using` closes the pipeline when `RunAsync` returns.

## Analyze a request

Inject the `Pipeline` into a handler and open a `Job` for each source. This endpoint accepts an image in the request body and returns the people found in it:

```csharp
app.MapPost("/people", async (HttpRequest request, Pipeline pipeline, CancellationToken ct) =>
{
    using var body = new MemoryStream();
    await request.Body.CopyToAsync(body, ct);
    var source = new Source(new Media.Upload(request.ContentType!, UploadContent.FromBytes(body.ToArray())));

    var people = new List<object>();
    try
    {
        await using var job = pipeline.SetSource(source);
        await foreach (var prediction in job.Predictions().WithCancellation(ct))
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

Try it with any JPEG:

```sh
curl -X POST -H "Content-Type: image/jpeg" --data-binary @photo.jpg http://localhost:5000/people
```

- `SetSource` returns a `Job` immediately. The server's response, including a refusal, arrives through the Job.
- `Job.Predictions()` yields one `Prediction` per processed frame and ends when the source does. For an image that is one prediction.
- `ct` is the request's `RequestAborted` token. When the client disconnects, the loop stops and `await using` cancels the Job.
- `X` and `Y` are the top-left corner of the bounding box, and `Width` and `Height` are its size, all in pixels of the source image. `prediction.SourceWidth` and `SourceHeight` give the size of the image.

Many requests can share the `Pipeline`. Each `SetSource` opens its own Job, and a Job reads only its own results.

## Throughput

A `Pipeline` processes its sources one after another, in the order you set them. Requests that share one `Pipeline` queue behind each other, and a slow image delays the ones after it. For more throughput, connect more `Pipeline` instances and spread requests across them.

A `Pipeline` holds at most 256 open sources. Past that, `SetSource` waits instead of failing: the Job gets a `Queued` message and starts when there is room. Up to 256 new sources can wait (a source the server held before a reconnect can push the list past that), and `Status().Waiting` counts them. When the waiting list is full, `SetSource` fails its Job with `CommandRejected` and the error `queue_full`. A finite source that waits 15 minutes with no progress fails the same way (time spent reconnecting counts), while a live source waits without a time bound; `Cancel()` removes a waiting source.

## Other sources

- **Video:** send an MP4 the same way, using `"video/mp4"`. `Predictions()` yields one prediction per frame, each with a `Timestamp` in nanoseconds, and ends when the video does.
- **A public URL:** `new Source(new Media.Url("https://..."))`. The EyePop server fetches the URL, so it must be reachable from the internet.
- **Large files:** `UploadContent.FromStream(() => File.OpenRead(path), length)` reads the file only when it is sent.

## Errors

An `EyePopException` carries a `Kind`. The SDK throws it only when retrying would fail the same way.

| Kind | Meaning |
|------|---------|
| `InvalidConfig` | The configuration is wrong, such as a missing `EYEPOP_API_KEY`. |
| `ExchangeFailed` | The API key was refused or could not be exchanged for a token. |
| `ConnectionFailed`, `UpgradeRefused` | The pipeline could not be reached or refused the socket. |
| `CommandRejected` | The server refused the pop or the source, such as a URL it could not fetch. |
| `Closed` | The pipeline was already closed. |

## Rules for real programs

- Read every Job you open. The SDK reads the socket only while a Job is being read, so an unread Job blocks the others.
- A Job has one reader. Call `Predictions()` or `Messages()`, and only once.

The `Pipeline` reconnects automatically when the socket fails. It notifies each open Job with `reconnecting` and `reconnected` messages, which `Job.Messages()` delivers.

## C# API notes

- Errors are thrown as `EyePopException`, with a `Kind`. Job messages are of type `JobMessage`. A source is `Source(Media, options)`, where `Media` is `Url`, `Asset`, `Upload` or `Group`.
- `Pipeline.ConnectAsync(config, pop, ct)`, `SetPopAsync`, `GetGraphAsync`, `PingAsync` and `CloseAsync` take a `CancellationToken`. `SetSource` and `Job.Cancel()` are synchronous. `Status()` returns a `PipelineStatus`.
- `Job.Messages()` and `Job.Predictions()` return `IAsyncEnumerable`. A second call throws `InvalidOperationException`.
- `Pipeline` and `Job` are `IAsyncDisposable`: disposing a Pipeline is `close()`, disposing a Job is `cancel()`.

## Go further

- [Examples](../examples/README.md): runnable scenarios, such as key points and captions.
- [SDK interface](../sdk-interface.md): every type and rule, including sources, `Pop`, errors, reconnects and backpressure.
