# Changelog

All notable changes to the SDKs are listed here. The format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/).

## [Unreleased]

### Added

- All languages: `QueuedMessage`, `ReconnectingMessage` and `ReconnectedMessage` are public generated types, and `RunMessage` includes them.
- All languages: the Events `OpenedEvent`, `ClosedEvent` and `FailedEvent`, which the SDK makes on a change of the Pipeline's state. They never travel on the wire. `FailedEvent` carries the same `cause` as `ReconnectingMessage`.

### Changed

- **Breaking, C#:** `Start`, `End`, `Usage` and `Dropped` are now `StartMessage`, `EndMessage`, `UsageMessage` and `DroppedMessage`.
- **Breaking, C#:** `EndReason` is now `EndMessageReason`.
- **Breaking, Go, Node, Python and Rust:** the generated types for `start`, `end`, `usage` and `dropped` are renamed the same way, to `StartMessage`, `EndMessage`, `UsageMessage` and `DroppedMessage`, with `EndMessageReason` for the reason of an `EndMessage`.
