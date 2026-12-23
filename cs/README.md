# EyePop C# SDK (Public Beta)

The C# SDK connects your .NET application to the EyePop pipeline API, which runs vision abilities on images and video and streams back predictions. This guide starts a console app from nothing, then adds the SDK to an ASP.NET Core app.

You need the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) or later and an EyePop API key from the [dashboard](https://dashboard.eyepop.ai). The API may change slightly before 5.0.0.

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

var path = args.Length > 0 ? args[0] : "photo.jpg";
var pop = new Pop(new Ability("eyepop.person:latest"));

await using var pipeline = await Pipeline.ConnectAsync(pop); // reads EYEPOP_API_KEY
var source = new Source(new Upload("image/jpeg", () => File.OpenRead(path)));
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

It prints the number of objects it found, here people: `9 objects` for a photo of nine people. Without `EYEPOP_API_KEY`, `ConnectAsync` throws `EyePopException` with kind `InvalidConfig`. `await using` closes the `Pipeline` when the program ends.

A script that processes one source can leave the `Pipeline` to the SDK. `Pipeline.RunOnce` connects, runs the source and closes. It returns the `Run` at once, so any failure, a missing key included, is thrown by the loop:

```csharp
await foreach (var prediction in Pipeline.RunOnce(pop, source))
{
    Console.WriteLine($"{prediction.Objects?.Count ?? 0} objects");
}
```

## Run the examples

The repository has a runnable example app with more scenarios, such as key points and captions. Clone [the repository](https://github.com/eyepop-ai/eyepop-sdk) and follow [the examples README](https://github.com/eyepop-ai/eyepop-sdk/blob/main/docs/examples/README.md).

## Add it to an ASP.NET Core app

In your web app's folder, or in a new one made with `dotnet new web`:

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

var builder = WebApplication.CreateBuilder(args);

var config = new Config(ApiKey: builder.Configuration["EyePop:ApiKey"]);
var pop = new Pop(new Ability("eyepop.person:latest"));

await using var pipeline = await Pipeline.ConnectAsync(pop, config);
builder.Services.AddEyePop(config);
builder.Services.AddSingleton(pipeline);

var app = builder.Build();
// ... map your endpoints
await app.RunAsync();
```

- `Config` holds the API key, the URLs, the account and the give-up limit. `ConnectAsync` takes what you leave unset from the environment: `EYEPOP_API_KEY`, `EYEPOP_URL`, `EYEPOP_AUTH_URL` and `EYEPOP_ACCOUNT_UUID`.
- `AddEyePop` registers the `Config`, so a service that connects a `Pipeline` of its own can take it in its constructor. `AddEyePop()` registers one that reads everything from the environment.
- The SDK exchanges the API key for a token when it connects and refreshes it as needed, so your code never handles the token.
- A `Pop` describes what the pipeline runs. Here it is the `eyepop.person:latest` ability.
- `ConnectAsync` returns once the pipeline is ready, so the app fails at startup rather than on the first request. It throws `EyePopException` with kind:
  - `InvalidConfig` if the configuration is missing or wrong.
  - `ExchangeFailed` if the key is refused.
  - `UpgradeRefused` if the server refuses the socket.
  - `CommandRejected` if the server refuses the pop.
  - `Closed` if the server closes the socket in a way the SDK does not retry, such as close code 1009, or because the pipeline stopped while it applied the pop.
- If you cancel its `cancellationToken`, it throws `OperationCanceledException`.
- It retries failures a retry can fix, such as an unreachable network, for up to 15 minutes by default (`GiveUpAfter` in `Config`). Then it throws the last failure, normally `ConnectionFailed`.
- `await using` closes the pipeline when `RunAsync` returns.

## Analyze a request

Inject the `Pipeline` into a handler and run each source through it. This endpoint accepts an image in the request body and returns the people found in it:

```csharp
app.MapPost("/people", async (HttpRequest request, Pipeline pipeline, CancellationToken cancellationToken) =>
{
    if (string.IsNullOrWhiteSpace(request.ContentType)) return Results.BadRequest("Set Content-Type, such as image/jpeg.");

    using var body = new MemoryStream();
    await request.Body.CopyToAsync(body, cancellationToken);
    var source = new Source(new Upload(request.ContentType, body.ToArray()));

    var people = new List<object>();
    try
    {
        await foreach (var prediction in pipeline.Run(source).WithCancellation(cancellationToken))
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
- Iterating a `Run` yields one `Prediction` per processed frame and ends when the source does. For an image that is one prediction. If a source that is not live ends with reason `Error`, it throws `EyePopException` with kind `CommandRejected` and `ErrorCode` set to `end_error`.
- `cancellationToken` is the request's `RequestAborted` token. When the client disconnects, the loop stops, and a loop that stops early cancels its Run.
- `X` and `Y` are the top-left corner of the bounding box, and `Width` and `Height` are its size, all in pixels of the source image. `prediction.SourceWidth` and `SourceHeight` give the size of the image.

Many requests can share the `Pipeline`. Each `pipeline.Run(source)` starts its own Run, and a Run reads only its own results.

## Throughput

A `Pipeline` processes its sources one after another, in the order you run them. Requests that share one `Pipeline` queue behind each other, and a slow image delays the ones after it. For more throughput, connect more `Pipeline` instances and spread requests across them.

A `Pipeline` holds at most 256 open sources. Past that, a new Run waits instead of failing: the Run gets a `QueuedMessage` and starts when there is room. Up to 256 new sources can wait, and `Status().Waiting` counts them. When the waiting list is full, the new Run fails with `CommandRejected` and the error code `queue_full`. A source that is not live and waits for `GiveUpAfter` (15 minutes by default) with no progress fails the same way (time spent reconnecting counts), while a live source waits without a time bound; `Cancel()` removes a waiting source.

## Other sources

- **Video:** send an MP4 the same way, using `"video/mp4"`. The Run yields one prediction per frame, each with a `Timestamp` in nanoseconds, and ends when the video does.
- **A public URL:** `new Source(new Url("https://..."))`. The EyePop server fetches the URL, so it must be reachable from the internet.
- **Large files:** `new Upload("video/mp4", () => File.OpenRead(path), length)` reads the file only when it is sent.
- **Options:** `new Source(media, Fps: "1/1")`. A `Source` also takes `Params`, `Roi`, `Camera` and `Live`, and `source with { Fps = "1/5" }` makes a variant. A `Pipeline` holds one live source at a time: a second is refused with `live_source_open`.
- **Parameters for one source:** give the ability an id, as in `new Ability("eyepop.vlm.image:latest", Id: 1)`, and key the values by it: `new Source(media, Params: new Dictionary<long, Params> { [1] = new() { ["prompt"] = "How many people?" } })`. The answer to a prompt is in `prediction.Texts`.
- **Live streams:** `new Source(new Url("rtsp://..."))`. An `rtsp`, `rtsps`, `rtmp` or `rtmps` URL is live by itself. Set `Live: true` for a live source that the URL does not show, such as a live stream over https or a live upload. Do not set `Live` on a `Group`: the server refuses it with `invalid_request`.
  - A live source is sent again each time its stream ends or fails, until you cancel it or close the `Pipeline`. That includes a stream that can never start, such as one with a wrong address or password. Before each resend the Run gets a `RetryingMessage` with the reason, the server's text when there is any, and the delay. Read it with `run.Messages()` or a handler. A reader that falls behind gets only the newest. The Run does not throw for it, `Status().LastError` does not show it, and a loop, `RunOnce` or `DrainAsync` never finishes. Set a timeout with a `CancellationToken` (`run.WithCancellation(token)` or `run.DrainAsync(token)`), or call `run.Cancel()`.
- **Cancel:** `run.Cancel()` stops a source. Disposing a `Run`, or stopping its loop early, does the same.
- **Every message:** `run.Messages()` yields every kind of message of the source, not only the predictions. Keep the Run in a variable to use it: `await using var run = pipeline.Run(source);`.

The SDK closes each upload stream once it has read it to the end, if the stream throws, when the `Run` ends or is cancelled, and when a reconnect replaces the socket (the SDK then opens the stream again). It has closed every stream by the time `CloseAsync` returns. Do not change the bytes you pass to `new Upload` until the `Run` ends, because the SDK does not copy them.

## Handlers

A handler observes messages and events without changing how you read. Make one with `Handler.On<T>` and pass it when you connect:

```csharp
using EyePop;
using EyePop.Protocol;

await using var pipeline = await Pipeline.ConnectAsync(pop, handlers:
[
    Handler.On<ReconnectingMessage>(m => Console.WriteLine($"reconnecting in {m.Delay} ms: {m.Cause.Kind}")),
    Handler.On<FailedEvent>(async e => await Console.Error.WriteLineAsync($"gave up: {e.Cause.Kind}")),
]);
```

- The function can be plain or `async`, a lambda or a method. The SDK awaits a `Task` or `ValueTask` it returns. It does not await a lambda that returns anything else you can await, such as a `ValueTask<T>` or the result of `ConfigureAwait`, so write that one as `async`.
- `T` is one message type, such as `PredictionMessage`, or one event type: `OpenedEvent`, `FailedEvent` or `ClosedEvent`. Any other type throws `ArgumentException`.
- A message handler is called for each message a Run's reader pulls, before the reader gets it. With three Runs being read, one reconnect attempt calls it three times. A reader that falls behind gets only the newest status message of each type, and so does its handler. If it throws, the loop throws its exception and the source is cancelled.
- An event handler is called when the `Pipeline` changes state, whether or not a Run is being read: `OpenedEvent` once connected, `FailedEvent` each time the `Pipeline` gives up, and `ClosedEvent` once it has closed. A `ConnectAsync` that fails throws and fires no event.
- Cancelling `ConnectAsync` does not wait for an `OpenedEvent` handler that has already started. The handler keeps running and gets no `ClosedEvent`, and what it throws later is discarded.
- The SDK notices a dropped socket only while it reads, which is while a Run is being read or a command is pending. On an idle `Pipeline`, `FailedEvent` can fire as late as your next Run or command.
- An event handler can call `CloseAsync`, but must not wait for other code that closes the `Pipeline` or reads a `RunOnce` Run: that code waits for the handler.
- If an `OpenedEvent` handler throws, `ConnectAsync` throws its exception. If a `FailedEvent` or `ClosedEvent` handler throws, `CloseAsync` throws the first such exception once the `Pipeline` has closed. With `RunOnce`, the loop throws it, or disposing the `Run` does if the loop was cancelled. With `RunOnce`, an `OperationCanceledException` that an event handler throws with the loop's own token is not a handler failure, so disposing the `Run` does not throw it. If the Run itself fails, the loop throws the Run's own error, and the handler's exception is not thrown.
- Handlers of a type run in the order you pass them, and the SDK awaits each one. A slow message handler slows its Run down, as a slow loop does.
- Handlers do not read. If they do all the work, read the Run with `await pipeline.Run(source).DrainAsync();`.

## Errors

An `EyePopException` carries a `Kind`. The SDK throws it only when a retry would fail the same way, or when it has stopped retrying. If your upload stream throws, the `Run` throws that exception instead.

| Kind | Meaning |
|------|---------|
| `InvalidConfig` | The configuration is wrong, such as a missing `EYEPOP_API_KEY`, or a value is refused, such as an ability name without a tag. |
| `ExchangeFailed` | The API key was refused or could not be exchanged for a token. |
| `ConnectionFailed` | The pipeline could not be reached, or the socket dropped. A `Run` or a call fails with it only when reconnecting gives up, after `GiveUpAfter` (15 minutes by default). |
| `UpgradeRefused` | The pipeline refused the socket. `Status` holds the HTTP status. |
| `CommandRejected` | The server refused the pop or the source, such as a URL it could not fetch, or a source that is not live ended with reason `Error`. `ErrorCode` holds the code, such as `queue_full`, `live_source_open` or `end_error`. |
| `Closed` | The `Pipeline` was closed, or the server closed the socket in a way the SDK does not retry, or kept closing it until the SDK gave up, or the pipeline stopped while it applied a pop. After such a `SetPopAsync` you can keep using the `Pipeline`. `CloseCode` and `ErrorCode` hold the close code and reason. |

## Rules for real programs

- Read every Run you open. The SDK reads the socket only while a Run is being read, so an unread Run blocks the others once it holds 256 messages. Status messages alone never fill a `Run`, because it holds only the newest unread one of each type. Predictions, `UsageMessage`, `DroppedMessage` and `EndMessage` all count.
- A Run has one reader. Iterate it, call `Messages()` or call `DrainAsync()`, and only once.
- Await `SetPopAsync`, `GetGraphAsync` and `PingAsync` outside a Run's loop and its message handlers. A Run with 256 unread messages stops the SDK from reading the socket, so the answer cannot arrive until the loop reads on.

The `Pipeline` reconnects automatically when the socket fails. It then sends each open source again, so a video starts over and can yield the same predictions twice. It notifies each open Run with a `ReconnectingMessage` before each attempt and a `ReconnectedMessage` once it is connected again. A `Run` whose reader falls behind gets only the newest of each. If reconnecting fails for `GiveUpAfter` (15 minutes by default), the Runs of sources that are not live end, and the `Pipeline` gives up unless a live source is open. Those Runs end with the last failure, normally `ConnectionFailed`, but possibly `ExchangeFailed`, `UpgradeRefused` or `Closed` if one of those was being retried. You can keep using the `Pipeline`: the next Run or command connects again.

Iterating a `Run` skips every message that is not a prediction. Use `Run.Messages()` or a handler to see them. For a source that is not live, `Messages()` delivers an `EndMessage` with reason `Error` as a message instead of throwing. A live source that ends this way is sent again, and `Messages()` delivers a `RetryingMessage` instead.

## The shapes

All types live in the `EyePop` and `EyePop.Protocol` namespaces. Every field in a response type is nullable: the server sends only what the ability produced. Each response record also keeps the server's original JSON in `Raw`.

**What you send** (see [sources and options](https://docs.eyepop.ai/platform/sources-and-options))

- `Config(PipelineUrl, AuthUrl, ApiKey, AccountUuid, GiveUpAfter)`: all optional. The URLs, key and account you leave unset come from the environment when you connect. `GiveUpAfter` is how long the SDK keeps trying to connect, to reconnect, and to send a source that is not live while the server is overloaded or its queue is full and makes no progress: 15 minutes by default, and `TimeSpan.MaxValue` never gives up. For retries it is checked when an attempt fails, so giving up can come a minute or more later. Failures less than 30 healthy seconds apart count as one series, so a drop soon after a long outage can end it without another try. To stop connecting at an exact time, use a `CancellationToken`.
- `Pop(params PopComponent[])`: what the pipeline runs, with the options `PostTransform`, `Defaults` and `DepthMap`. A component is one of:
  - `Ability(Name, Params, Id)`: an ability by its alias with a tag, such as `eyepop.person:latest`, or by its UUID. Any other name throws `InvalidConfig`. `Params` is a dictionary of strings, numbers, booleans, nulls, `JsonNode`s, `JsonElement`s, and lists and dictionaries of these. Any other value throws `InvalidConfig`. Pass bytes as a base64 string.
  - `RawComponent(JsonObject)`: the JSON of any other component, sent unchanged. The [examples](https://github.com/eyepop-ai/eyepop-sdk/blob/main/docs/examples/README.md) use it to chain abilities. Use it too for a legacy ability whose id is not a UUID: `{"type":"inference","abilityUuid":"<id>"}`.
- `PopDepthMap(Ability, ToWorld)`: the depth ability for `Pop.DepthMap`, named the same way as an `Ability`.
- `Source(Media, Params, Roi, Camera, Fps, Live)`: what to process and how. `Live` is needed only when the URL does not show that the source is live. Do not set it on a `Group`. Only `Media` is required, and it is one of:
  - `Upload(contentType, bytes)` or `Upload(contentType, open, length)`: bytes you send, held in memory or read from a stream that `open` returns.
  - `Url(address)`: a URL the EyePop server can reach.
  - `Asset(uuid)`: an asset EyePop already holds.
  - `Group(...)`: several `Url`s and `Upload`s the ability sees together.
- `Params`: parameter values for this source only, by `Ability.Id`. Each `Params` is a dictionary that takes the values `Ability.Params` takes.

The SDK copies a pop and a source when you pass them, except the bytes of an upload. A value JSON cannot hold, such as `NaN`, throws `InvalidConfig` in that call, or in the loop with `RunOnce`.

**What you get back** (see [the response format](https://docs.eyepop.ai/platform/response-format))

- `Prediction`: one processed frame. It has `Objects`, `Classes`, `Texts`, `KeyPoints`, `Meshes`, `Depth` and `Tokens`, plus `SourceWidth`, `SourceHeight`, `Timestamp` and `SourceId`.
- `PredictedObject`: `ClassLabel`, `Confidence`, and the box as `X`, `Y`, `Width`, `Height`. It can hold nested `Objects`, `Classes`, `Texts`, `KeyPoints` and `Meshes`, so a pop that crops a person and finds joints returns the joints inside that person.
- `PredictedClass(ClassLabel, Confidence)`, `PredictedText(Text, Confidence)` and `PredictedKeyPoints(Points, Confidence)`: the other result kinds.
- `RunMessage`: what `Run.Messages()` yields. The kinds are `PredictionMessage`, `StartMessage`, `EndMessage`, `UsageMessage`, `DroppedMessage`, `QueuedMessage`, `RetryingMessage`, `ReconnectingMessage` and `ReconnectedMessage`.
  - A `Run` holds at most one unread message of each of these types: `RetryingMessage`, `ReconnectingMessage`, `ReconnectedMessage`, `QueuedMessage` and `StartMessage`. A newer one replaces it, so a reader or handler that falls behind gets only the newest. Predictions, `UsageMessage`, `DroppedMessage` and `EndMessage` are never replaced.
  - `EndMessage` carries `Reason`: `Eos` (the source reached its end), `Error`, `Preempted` or `Stopped` (you cancelled it). With `Error`, `Message` holds the server's text when it sent any.
  - `DroppedMessage` carries `Count`, the predictions of a live source that were dropped because you read too slowly.
  - `UsageMessage` carries the compute used since the source was last sent, so its total starts again from zero when the SDK sends a source again, after a `RetryingMessage` or a reconnect.
  - `ReconnectingMessage` carries `Attempt`, `Delay` in milliseconds and `Cause`, whose `Kind` is text such as `connection_failed`.
  - `RetryingMessage` means that this source is about to be sent again: a live source ended or failed, or the server was too busy to take a source. It carries `Reason` (`Eos`, `Error` or `Overloaded`), `Attempt`, `Delay` in milliseconds, and the server's `ErrorCode` and `Message` when it sent them. `Attempt` follows the backoff of the whole `Pipeline`, so reconnects and other sources count too, and it starts again at 1 after 30 healthy seconds. The next prediction shows that the source works again.

## Using a `Pipeline` and a `Run`

- `Pipeline.ConnectAsync(pop, config, handlers, cancellationToken)` and `Pipeline.RunOnce(pop, source, config, handlers)` need only the pop, and the source. Name an argument to skip the ones before it, as in `ConnectAsync(pop, handlers: [...])`. Without a `Config`, the configuration comes from the environment.
- `SetPopAsync`, `GetGraphAsync`, `PingAsync`, `CloseAsync` and `Run.DrainAsync` take a `CancellationToken`. `Run` and `Run.Cancel()` are synchronous.
- `Status()` returns a `PipelineStatus` with `Id`, `State`, `Reconnects`, `Waiting`, `LastError`, `Malformed` and `LastMalformed`.
- A `Run` is an `IAsyncEnumerable<Prediction>`. `Run.Messages()` returns an `IAsyncEnumerable<RunMessage>`. A second reader throws `InvalidOperationException`.
- `Pipeline` and `Run` are `IAsyncDisposable`. Disposing a `Pipeline` is `CloseAsync()`, and disposing a `Run` is `Cancel()`. Read or dispose the `Run` of `RunOnce`: its `Pipeline` stays open until then.

Source and issues: https://github.com/eyepop-ai/eyepop-sdk
