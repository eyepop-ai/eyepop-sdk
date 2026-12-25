# Changelog

All notable changes to the SDKs are listed here. The format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/).

## [Unreleased]

Version 5 is a new SDK for the EyePop pipeline API, TypeScript first.

### Added

- TypeScript: `eyepop.run(pop, source)` finds things in a photo, a list of photos, a video file, an address or a livestream, in Node or a browser.
- TypeScript: `eyepop.connect(pop)` keeps a pipeline for many runs.
- TypeScript: every failure is an `EyePopError` with a `code`, and the SDK tries again when EyePop is busy or the network drops.

### Changed

- **Breaking:** the next version of every SDK is 5.0.0, because `eyepop` 4.0.0 to 4.9.1 on PyPI are the earlier Python SDK. The Go module path is `github.com/eyepop-ai/eyepop-sdk/go/v5`.
- **Breaking, TypeScript:** ES modules only, for Node 24 or later and browsers. `EYEPOP_URL` is the address of the pipeline API, not the compute API.
- **Breaking, TypeScript and Python:** types are plain, with the names and values of the JSON.

### Removed

- **Breaking, C#:** the API of 4.0.0-pre.1.
- **Breaking, Go and Rust:** the generated types.
