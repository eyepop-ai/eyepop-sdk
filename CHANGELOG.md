# Changelog

All notable changes to the SDKs are listed here. The format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/).

## [Unreleased]

Version 5 is being written from the start, TypeScript first.

### Added

- TypeScript: a source can be an object with options that go to EyePop unchanged, such as `{ file, roi }` or `{ media, fps }`. `live: true` plays an address as a livestream.
- TypeScript: `{ media: file }` uploads a video file, a `File` or a `Blob`, and plays it.
- TypeScript: a string without a scheme, such as `'clip.mp4'`, is a path. Node reads the file and uploads it, typed by its extension; a browser gives an `EyePopError`.
- TypeScript: `{ group: [...] }` looks at several images together and gives one result.
- TypeScript: `eyepop.run(pop, photo)` looks at one photo, in a browser or in Node, and gives back every prediction and the compute units used. You can `await` it or listen to its events.
- TypeScript: `eyepop.run(pop, address)` follows a livestream, or a photo or video behind a link, with `result`, `end` and `error` events and `stop()`. `end` gives a `reason`: `eos`, `stopped` or `preempted`. A livestream reconnects when the connection drops.
- TypeScript: an ability name without a tag gets `:latest`, so `eyepop.person` runs `eyepop.person:latest`.
- TypeScript: `run` takes a list of photos and addresses. Each item gives its own results, one that fails holds its `error`, and a list of only photos can be awaited.
- TypeScript: `eyepop.connect(pop)` gives back a pipeline that runs many sources, until `close()`. Each video or livestream gets its own connection.
- TypeScript: `eyepop.run` and every pipeline share one token, so your API key is exchanged once, not again for each pipeline.
- TypeScript: when EyePop is busy, fails at its end, or the network drops, the SDK tries again with random, growing waits: a photo or a video within `timeoutMs` (15 minutes by default), a livestream until it is stopped.
- TypeScript: every run has a `status` event: `retrying` before each new try, and, for an address, a list or a group, what EyePop reports it waits for, such as a model that is still starting.
- TypeScript: EyePop's warnings about an address, a video, a list of photos or a group, such as an output that drops events, come as a `status` with `state` `warning`, a `message` and `info`.
- TypeScript: a livestream read too slowly gives a `status` with `state` `dropped` and the `count` of predictions EyePop left out.
- TypeScript and Python: the `Pop` type describes every step of a Pop, such as `forward` and `tracking`, so an editor suggests the settings and a typo is an error.
- TypeScript: an optional last argument takes an API key or a JWT, the account, the URLs and `timeoutMs`.
- TypeScript: every failure at EyePop or on the network is an `EyePopError` with a `code`, a `message` and a `cause`. The `message` is EyePop's own, unchanged; the SDK writes one only for its own codes, such as `connection_failed`.
- TypeScript: an example web page that finds the people in front of your webcam or in a photo you pick, and shows the JSON.
- TypeScript: every exported type and function has documentation that an editor shows on hover.
- TypeScript: `EyePopError.code` lists the known codes, such as `'unauthorized'`, so an editor suggests them. A code it does not list still fits.
- TypeScript and Python: the `setSource` type has more of EyePop's source options, such as `motionDetect`, `outputs` and `dataset`.
- TypeScript and Python: `ErrorCode` is generated from the protocol, and also lists EyePop's codes for assets, datasets, stalled uploads and tokens without a user.
- TypeScript: Node and every other runtime each get their own build, picked by the package's `exports`, so a browser bundle holds no Node code.

### Changed

- **Breaking:** the next version of every SDK is 5.0.0, not 4.0.0, because `eyepop` 4.0.0 to 4.9.1 on PyPI are the earlier Python SDK. The Go module path is now `github.com/eyepop-ai/eyepop-sdk/go/v5`.
- **Breaking, TypeScript and Python:** types are plain, with the names and values of the JSON. In Python each type is a `TypedDict`. The TypeScript package exports only the types that `eyepop.run` uses.
- **Breaking, TypeScript and Python:** `RawComponent` and `Ability` are gone. Each kind of step has its own type.
- **Breaking, TypeScript:** the package is ES modules only, for browsers and Node 24 or later.
- **Breaking, TypeScript:** `EYEPOP_URL` is the address of the pipeline API. In the earlier SDK it was the compute API.

### Removed

- **Breaking, C#:** the whole API of 4.0.0-pre.1. The new one is not written yet.
- **Breaking, Go and Rust:** the generated types.
