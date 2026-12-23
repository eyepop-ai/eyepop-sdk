# Changelog

All notable changes to the SDKs are listed here. The format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/).

## [Unreleased]

### Added

- All languages: `QueuedMessage`, `ReconnectingMessage` and `ReconnectedMessage` are public generated types, and `RunMessage` includes them.
- All languages: `RetryingMessage`, a `RunMessage` with `Reason`, `Attempt`, `Delay`, `ErrorCode` and `Message`. In the C# SDK a Run gets it when its source is about to be sent again, because its live stream ended or failed or the server was overloaded. A camera with a wrong address or password no longer looks like a quiet one. The other languages have the type, but no Run yet.
- All languages: the Event types `OpenedEvent`, `ClosedEvent` and `FailedEvent`. The C# SDK makes them, on a change of the Pipeline's state. In the other languages they are only types for now. They never travel on the wire.
- All languages: one `Cause` type, `{kind, status, closeCode, errorCode}`, which `ReconnectingMessage` and `FailedEvent` share.
- C#: handlers. `Handler.On<T>(...)` observes one Message or Event type with a plain or `async` function; pass handlers to `Pipeline.ConnectAsync` or `Pipeline.RunOnce`.
- C#: `Pipeline.RunOnce(pop, source, ...)` connects, runs one source and closes.
- C#: `Run.DrainAsync()` reads a Run to its end.
- C#: `Ability` and `RawComponent` are the components of a `Pop`.
- C#: `Params`, a dictionary of parameter values for one source, keyed by `Ability.Id` in `Source.Params`.
- C#: `Config.GiveUpAfter` sets how long the SDK keeps trying to connect, to reconnect, and to send a source that is not live while the server is overloaded or its queue is full and makes no progress. The default stays 15 minutes.
- C#: `services.AddEyePop(config)` registers the `Config` for dependency injection. The package now depends on `Microsoft.Extensions.DependencyInjection.Abstractions`.

### Changed

- **Breaking:** the next version of every SDK is 5.0.0, not 4.0.0, because `eyepop` 4.0.0 to 4.9.1 on PyPI are the earlier Python SDK. The Go module path is now `github.com/eyepop-ai/eyepop-sdk/go/v5`.
- **Breaking, C#:** `Pipeline.ConnectAsync(config, pop, ct)` is now `ConnectAsync(pop, config, handlers, cancellationToken)`, where only the pop is required. Without a `Config`, the configuration comes from the environment.
- **Breaking, C#:** `Source` is one value: `new Source(media, Params, Roi, Camera, Fps, Live)`. `SourceOptions` is gone, and `Params` is a dictionary by `Ability.Id` instead of a list of `ComponentParams`, with the values `Ability.Params` takes.
- **Breaking, C#:** `Media.Url`, `Media.Asset`, `Media.Upload`, `Media.Group` and `Media.Member` are now `Url`, `Asset`, `Upload`, `Group` and `Member` in the `EyePop` namespace. `Asset.AssetUuid` is now `Uuid`, and `Group` takes its members as `params` and holds them in an array.
- **Breaking, C#:** `new Upload(contentType, bytes)` and `new Upload(contentType, open, length)` replace `UploadContent`.
- **Breaking, C#:** every `CancellationToken` parameter is named `cancellationToken`, not `ct`.
- **Breaking, C#:** `Config` is now what `ConfigArgs` was: `new Config(PipelineUrl, AuthUrl, ApiKey, AccountUuid)`, all optional text, and `GiveUpAfter`. Text that is unset comes from the environment when you connect, and a missing or wrong value makes `ConnectAsync` throw `InvalidConfig`.
- **Breaking, C#:** `Pop` moved to the `EyePop` namespace and is built with `new Pop(params PopComponent[])`. `PostTransform`, `Defaults` and `DepthMap` are set in an object initializer.
- **Breaking, C#:** `Ability` replaces `InferenceComponent`: `new Ability(name)` takes an alias with a tag, such as `eyepop.person:latest`, or a UUID, and throws `InvalidConfig` for anything else. Reach a legacy ability whose id is not a UUID with a `RawComponent`. `Params` is a dictionary, not a `JsonObject`.
- **Breaking, C#:** `PopDepthMap` moved to the `EyePop` namespace and names its ability the same way: `new PopDepthMap(ability, toWorld)`. Its `AbilityUuid`, `Raw`, `FromJson` and `ToJson` are gone, and it cannot name a legacy ability whose id is not a UUID.
- **Breaking, C#:** `EyePopException.Error` is now `ErrorCode`, and the constructor parameter `error` is now `errorCode`.
- **Breaking, C#:** `RawComponent` and `PopComponent` moved to the `EyePop` namespace. `RawComponent` takes the component's whole `JsonObject`, and its `Type` is gone: read `Json["type"]`.
- **Breaking, C#:** `ConnectAsync`, `SetPopAsync` and `Pipeline.Run` copy the pop or source they are given, and throw `InvalidConfig` when it holds a value JSON cannot hold, such as `NaN`.
- **Breaking, C#:** a Run delivers the generated `QueuedMessage`, `ReconnectingMessage` and `ReconnectedMessage` instead of `Queued`, `Reconnecting` and `Reconnected`. `ReconnectingMessage.Delay` is in milliseconds, not a `TimeSpan`, and its `Cause` is a `Cause` (`Kind`, `Status`, `CloseCode`, `ErrorCode`), not an `EyePopException`. Their counts are `long`.
- **Breaking, C#:** `Start`, `End`, `Usage` and `Dropped` are now `StartMessage`, `EndMessage`, `UsageMessage` and `DroppedMessage`.
- **Breaking, C#:** `EndReason` is now `EndMessageReason`.
- C#: a Run holds at most one unread message of each of these types: `RetryingMessage`, `ReconnectingMessage`, `ReconnectedMessage`, `QueuedMessage` and `StartMessage`. A reader or handler that falls behind gets only the newest of each, not every one. Predictions, `UsageMessage`, `DroppedMessage` and `EndMessage` are never replaced. Status messages alone no longer fill an unread Run and stop the other Runs.
- **Breaking, Go, Node, Python and Rust:** the generated types for `start`, `end`, `usage` and `dropped` are renamed the same way, to `StartMessage`, `EndMessage`, `UsageMessage` and `DroppedMessage`. Go and Rust also have `EndMessageReason` for the reason of an `EndMessage`.

### Removed

- **Breaking, C#:** `Config.FromEnvironment`, both overloads, and `ConfigArgs`. Nothing replaces the overload that reads a dictionary: pass the values in a `Config`.
- **Breaking, C#:** `Queued`, `Reconnecting` and `Reconnected`.
- **Breaking, C#:** `InferenceComponent`, and `FromJson`, `ToJson` and `Raw` on `Pop`, `PopComponent` and `RawComponent`. Pass each component's JSON to `new RawComponent(json)`.
- **Breaking, Go, Node and Rust:** the generated `Pop`, `PopComponent`, `InferenceComponent`, `RawComponent` and `PopDepthMap` are internal. These languages have no public `Pop` until their own API lands.
- **Breaking, Node and Python:** the generated types are plain types with the names and values of the JSON. They have no decoders and no `raw` member. In Python each type is a `TypedDict`.
- **Breaking, Node:** the package is one ES module for browsers and Node 24 or later.

### Fixed

- C#: after a reconnect whose pop the server refused, when two `SetPopAsync` calls are in flight and the first is refused, the second one that works clears the error. Later commands and Runs no longer fail with it.
- C#: cancelling a queued Run whose source was waiting to be sent again when the connection dropped no longer makes the next reconnect wait longer or give up sooner.
- C#: a source whose URL starts with `rtsp://`, `rtsps://`, `rtmp://` or `rtmps://` is live without `Live: true`, as it is on the server. It no longer gives up after 15 minutes of failed reconnects or of waiting for room, and it is sent again when its stream ends or fails, so its Run no longer throws `end_error`: set a timeout or cancel it. Do not set `Live: true` on a `Group`: the server refuses it with `invalid_request`.
