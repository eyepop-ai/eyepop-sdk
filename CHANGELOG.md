# Changelog

All notable changes to the SDKs are listed here. The format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/).

## [Unreleased]

### Added

- Rust: the `eyepop` crate, on Tokio. `Client::run` runs a photo, many photos, a video or a livestream, and `Client::connect` keeps a pipeline to run more on. A photo can be awaited, and every run can be read as a stream of results, statuses and its end.
- Rust: a source that records gives a status with state `StatusState::Recording` and its `media_id`, and `Client::recording` reads it back: `range`, a `frame`, a `clip`, and `dataset_status`.
- Rust: `Config` sets the API key or JWT, the account, the URLs, the timeout and the user agent.
- Rust: `ErrorCode` and `StatusState` name the known error codes and states of a run, and keep a value EyePop adds later as `Other`.
- TypeScript: a source that records gives a `recording` status with its `mediaId`, and the `mediaId` is on each `Result`. A livestream that reconnects starts a new recording, with a new id.
- TypeScript: `droppedFrames` on `end` says how many frames of a livestream EyePop skipped to keep up.
- TypeScript: a single photo with `mediaCacheSeconds` or `dataset` is recorded, and its `Result` has the `mediaId`. Until now only a photo in a list was, or an asset or a group.
- TypeScript: `eyepop.recording(mediaId)` reads a recording back, during its run or later: `range`, a `frame`, a `clip`, and `datasetStatus` for a recording kept in a dataset.
- C#: a source that records gives a `Status` with state `StatusState.Recording` and its `MediaId`, and the `MediaId` is on each `Result`. A livestream that reconnects starts a new recording, with a new id.
- C#: `RunEnd.DroppedFrames` says how many frames of a livestream EyePop skipped to keep up.
- C#: a single `Photo` with `MediaCacheSeconds` or `Dataset` is recorded, and its `Result` has the `MediaId`. Until now only a photo in a list was, or one from an address or an asset.
- C#: `eyepop.Recording(mediaId)` reads a recording back, during its run or later: `RangeAsync`, `FrameAsync`, `ClipAsync`, and `DatasetStatusAsync` for a recording kept in a dataset.

### Changed

- **Breaking, Python:** types are plain, with the names and values of the JSON.

### Fixed

- TypeScript: a list no longer fails as a whole on an error such as an expired JWT once an item has given a result without an error. What is running goes on, a photo not yet sent gives a `Result` with that `error`, and the list ends.
- TypeScript: a failed item of a list keeps the compute units EyePop reported for it, for a photo and for a video or livestream.

## TypeScript 5.0.3 and C# 5.0.3 - 2026-12-29

### Added

- TypeScript and C#: `recordingQuality` on a source (`standard`, `high` or `highest`) says how much of the frames a recording keeps where EyePop encodes it.
- TypeScript and C#: `motionPreRoll` and `motionPostRoll` in the `defaults` of a Pop.
- TypeScript and C#: `motions` on a prediction says when the motion around a frame began and was over.

### Fixed

- TypeScript and C#: the option to record only around motion is `recordMotionOnly`, the name EyePop takes. It was `mediaCacheMotionOnly`, which EyePop refuses. It encodes the recording again by itself, so `mediaCacheReencode` can be left out.

## TypeScript 5.0.2 and C# 5.0.2 - 2026-12-28

C# 5.0.2 has no changes. It is released with TypeScript 5.0.2 so the two stay at one version.

### Added

- TypeScript: the `StatusState` type names the known states of a run. `Status.state` still takes any string.

## C# 5.0.1 - 2026-12-27

### Changed

- C#: the NuGet readme shows how to install and run a photo, and links to the guide at [docs.eyepop.ai/sdks/cs](https://docs.eyepop.ai/sdks/cs).

## TypeScript 5.0.1 - 2026-12-27

TypeScript 5.0.0 never reached npm, so 5.0.1 is the first version there.

### Added

- TypeScript: a photo can be an asset of a dataset, `{ assetUuid }`, alone or in a list.

### Changed

- **Breaking, TypeScript:** `new EyePopError(code, message, cause)` takes the message second and the cause third. `cause` is still what the server or `fetch` said.
- **Breaking, TypeScript:** the `SourceOptions` type no longer has `whip`, which EyePop refused on every source the SDK sends.

## TypeScript 5.0.0 and C# 5.0.0 - 2026-12-27

Version 5 is a new SDK for the EyePop pipeline API, in TypeScript and C# first.

### Added

- TypeScript: `eyepop.run(pop, source)` finds things in a photo, a list of photos, a video file, an address or a livestream, in Node or a browser.
- TypeScript: `eyepop.connect(pop)` keeps a pipeline for many runs.
- TypeScript: every failure is an `EyePopError` with a `code`, and the SDK tries again when EyePop is busy or the network drops.
- C#: `RunAsync(pop, photos)` runs a list of photos over one socket, in order, with `Photo.FromGroup`, `Photo.FromAsset` and `Photo.FromUrl`. `RunStreamingAsync(pop, sources)` plays a mixed list of photos, groups, assets, videos and livestreams.
- C#: `EyePopClient.Connect(pop)` gives a `Pipeline` that keeps the Pop, with the same `RunAsync` and `RunStreamingAsync`. Disposing it cancels its runs, and a run after that throws `ObjectDisposedException`.

### Changed

- **Breaking:** every SDK moves to version 5, because `eyepop` 4.x on PyPI is the earlier Python SDK. The Go module path is `github.com/eyepop-ai/eyepop-sdk/go/v5`. Each SDK releases on its own until all five are written; then they release together at one version.
- **Breaking, TypeScript:** ES modules only, for Node 24 or later and browsers. `EYEPOP_URL` is the address of the pipeline API, not the compute API. Types are plain, with the names and values of the JSON.
- **Breaking, C#:** the wire types are generated from the protocol schema, in the namespace `EyePop.Protocol`. A union, such as a Pop component, is a struct with one field per kind, so `new InferenceComponent { ... }` still goes where a component goes. `PopForwardOperatorType` is `OperatorType`, `SourceMode` is `SetSourceMode`, `SourceEvent` is `SetSourceEvent` and `Tracker.BotSort` is `Tracker.Botsort`. `RoiRectangle` and `RoiContour` take their values in a constructor. `ComponentParams.Values` is a `Dictionary<string, object>`, the lists in `SourceOptions` are `List`, and `PopSelect.Mode` is optional and no longer sent unless set. `Prediction.Objects` is nullable in its type, though every `Result` still lists its objects. A prediction keeps only the members the schema describes.
