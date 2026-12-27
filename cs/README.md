# EyePop for C#

Find things in photos, videos and livestreams, in .NET 10 or later. Not released yet.

## Install

```sh
dotnet add package EyePop.Sdk --prerelease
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

The first argument is an ability name or a whole `Pop`. The second is a photo: a `byte[]`, a `Stream`, or one of `Photo.FromFile`, `Photo.FromUrl`, `Photo.FromAsset` and `Photo.FromGroup`.

Every run gives each answer as a `Result`, the same shape for every source: `Source`, `Predictions` and `ComputeUnits`. `Objects` is always a list, empty when nothing was found.

## A video or a livestream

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

## Many photos

```csharp
IReadOnlyList<Result> results = await eyepop.RunAsync("eyepop.person:latest", [Photo.FromFile("a.jpg"), Photo.FromFile("b.jpg")]);
```

Results come in the same order. A photo that failed has its `Error` on its `Result`, and costs the others nothing.

## A whole Pop

```csharp
var pop = new Pop
{
    Components =
    [
        new InferenceComponent
        {
            Ability = "eyepop.person:latest",
            Forward = new PopForward
            {
                Operator = new PopForwardOperator { Type = OperatorType.Crop },
                Targets = [new InferenceComponent { Ability = "eyepop.person.2d-body-points:latest" }],
            },
        },
    ],
};

Result result = await eyepop.RunAsync(pop, photo);
```

This finds each person, crops them and finds the points of their body.

## A pipeline to keep

```csharp
await using var pipeline = eyepop.Connect("eyepop.person:latest");
Result result = await pipeline.RunAsync(photo);
```

A pipeline has the same `RunAsync` and `RunStreamingAsync`. Disposing it stops every run of the pipeline.

## Settings

`EyePopOptions` overrides the environment:

```csharp
var eyepop = new EyePopClient(new EyePopOptions { Jwt = jwt, Timeout = TimeSpan.FromMinutes(1) });
```

| Setting       | Environment variable  | Default                                   |
| ------------- | --------------------- | ----------------------------------------- |
| `ApiKey`      | `EYEPOP_API_KEY`      |                                           |
| `Jwt`         | `EYEPOP_JWT`          |                                           |
| `AccountUuid` | `EYEPOP_ACCOUNT_UUID` | the key's account                         |
| `PipelineUrl` | `EYEPOP_URL`          | `https://pipeline.eyepop.ai`              |
| `AuthUrl`     | `EYEPOP_AUTH_URL`     | picked from `PipelineUrl`                 |
| `Timeout`     |                       | 15 minutes, how long the SDK keeps trying |

A `Jwt` wins over an `ApiKey`.

## Errors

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
