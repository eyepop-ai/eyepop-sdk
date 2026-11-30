# The Language SDK interface: the pipeline socket

The public interface of every Language SDK, written once and without a language. Decisions and their reasons are in [ADR 0002](adr/0002-one-pipeline-socket-interface-for-every-language-sdk.md). Terms are in [`GLOSSARY.md`](../GLOSSARY.md). The wire contract is the pipeline API's socket contract; the machine-readable form is `protocol/`.

A language renders this with its own casing (`setSource`, `SetSource`, `set_source`) and its own failure idiom. It adds no concept, and it omits none.

## Scope

The pipeline API's WebSocket, `GET /api/v1/pipeline`, and the one HTTP call that gets a token for it. Out of v1: the one-image `POST`, the Data API, WHIP commands, socket pooling.

## Values

All values are immutable. A value that holds a raw JSON field exposes it unchanged.

**Config**: what a Pipeline needs, built once and passed in.
- `pipelineUrl`, the pipeline API root.
- `auth`, either `Exchange{authUrl, apiKey}` or `Anonymous`.
- `accountUuid`, optional, sent on the exchange (as 32 hex digits, no hyphens: the auth service refuses the hyphenated form with 403) so the token carries the account claim. A token without it runs the socket unbilled.

Construction refuses what cannot work: an `Exchange` without an API key, an API key without an auth URL, plain `http` to a host that is not loopback (`localhost`, `127.0.0.0/8` or `::1`). Nothing downstream re-checks.

**Environment**: a named row of `{pipelineUrl, authUrl}`.

| name | pipelineUrl | authUrl |
|---|---|---|
| `production` (default) | `https://pipeline.eyepop.ai` | `https://compute.eyepop.ai` |
| `staging` | `https://pipeline.staging.eyepop.xyz` | `https://compute.staging.eyepop.xyz` |
| `local` | `http://127.0.0.1:9002` | none, so `Anonymous` |

**Ability**: a name or alias (`eyepop.person:latest`) or a uuid, plus `params`.

**Pop**: `components`, and optionally `defaults`, `postTransform`, `depthMap`. An inference component holds an Ability. Component kinds not yet typed are raw JSON. `ability(name, params)` builds a Pop of one inference component.

**Source**: one of `Url`, `Asset`, `Upload{contentType, content}`, `Group{members}`, with the options the socket takes: `params`, `roi`, `camera`, `fps`, `live`. There is no `mode` option: the SDK never sends one, and the pipeline applies its default (queue). A group member is a `Url` or an `Upload`, in the order the ability sees them. `content` is bytes, or a function that opens a new byte stream, with an optional known length. A stream that can be read only once is not accepted, because a reconnect sends the upload again ([ADR 0006](adr/0006-the-pipeline-supervises-its-socket.md)).

**Message**: a tagged union of what a Job delivers: `start`, `prediction`, `dropped`, `usage`, `end`, and two messages the Pipeline adds and the server never sends, `reconnecting` (with `cause`, an Error, `attempt` and `delay`) and `reconnected`; `protocol/` has a schema for each, in no union, so a server cannot send them. A source ending with `end` reason `error` is an ordinary message. The server's other messages (`result`, `send`, `credit`, `done`, `pong`, `error`) are internal: the SDK acts on them and the caller never sees them.

**Prediction**: what the pipeline reports for one processed frame, built from the `prediction` object of a `prediction` message. The pipeline sends prediction format v4 on the socket, so the legacy keys of v1 (`classId`, per-object `id`, `traceId`) are not typed. Every field is optional. Nested values are typed: `objects` (which nest), `classes`, `texts`, `keyPoints`, `meshes`, `depth`, `mask`, `track_events`. `tokens` and `details` stay raw JSON, `raw` and `features` are not named fields and are reachable only in the original JSON object, and base64 values (`depth.values`, `depth.world`, `mask.bitmap`, `mask.world`) stay strings. `depth.semantic` is an open string. The original JSON object is kept unchanged beside the typed fields, and the `prediction` message keeps it too. A value the typed fields cannot hold leaves them all empty and the JSON object intact: the fallback is all-or-nothing, so one bad `objects[3].x` leaves `objects[0..2]` unread too, and encoding such a Prediction writes it without every member the schema names, while the JSON object keeps them all. `embeddings`, `motions`, `source_url`, `source_type`, `system_timestamp` and `offset_duration` are not typed fields: they stay in the JSON object. A selected prediction (`selected` is true) describes an earlier frame and arrives after later ones. The schema is `protocol/schema/prediction.json`, shared by every surface that reports a prediction ([ADR 0004](adr/0004-shared-prediction-schema-typed-view-over-raw-object.md)).

**Error**: `kind`, plus `status`, `closeCode`, `error` and `message` where they apply. Kinds: `invalid_config`, `exchange_failed`, `connection_failed`, `upgrade_refused`, `command_rejected`, `closed`. A command the server refuses is `command_rejected`, with the server's code in `error`, for example `queue_full` or `live_source_open`. An error never holds the API key or a token. The caller receives an Error only when a retry would fail the same way. A failure a retry can fix is the `cause` of a `reconnecting` message instead (see "Supervision").

## Pure core

No IO, no clock, no environment.
- `encode(Command) → Frame`, for `setPop`, `setSource`, `stopSource`, `getGraph`, `ping`, `quit` and the upload frames.
- `decode(Frame) → ServerMessage | Malformed`. A `ServerMessage` is any message the server sends. It is internal: the shell passes the ones a Job delivers on as the public `Message`. It never throws. A message whose `type` the SDK does not know decodes as an unknown message, which the shell ignores, so a newer server does not break an older SDK. The known types are the tags of `message` in `protocol/`, never a second list. `Malformed` (not JSON, or a known `type` missing required fields) is skipped by the shell: it is logged and counted in `status()` with the last one seen, and the socket stays open.
- `step(State, Input, time, random) → (State, Outputs)`, where `State` tracks the current pop, open sources with their Source, upload credit, the current upload, when reconnecting began, when the token expires, since when the shell has waited for a frame, the armed timers, and what `status()` reports (reconnects, malformed frames, the last Error). `Input` is a command from the caller, a decoded message, a frame the shell could not decode, a failure the shell observed (a status, a close, a silent socket), an exchange that succeeded and when its token expires, a socket that opened, the shell starting to wait for a frame, a timer whose delay ran out, the bytes the shell read for an upload, or the failure of the caller's own upload stream. `Outputs` are frames to send, the id the state gave a new command or Job, messages for Jobs and the one outcome each Job closes with, answers and failures for commands, the acceptance of a socket that opened, a request to close the socket, a request to open one now (saying whether to exchange the key first), a request to start or cancel a timer (the wait before a reconnect opens its socket, the delay before a source is sent again), a request to read upload bytes, or a request to go idle. Time and random arrive as arguments, so the same inputs always give the same outputs. Every rule of the failure table and of "Supervision" below is decided here; the shell keeps only the IO, the timers it is asked for, the demand gate of "Backpressure and closing", the token, decoding a frame and reading an upload's bytes.
  - The state chooses every id (commands and Jobs share one counter) and reports it in the outputs, so an id cannot repeat.
  - A command given while no socket is open is kept and sent when one opens: a reconnect sends `setPop`, then the commands that never got an answer, then the sources.
  - An upload is read by the shell, never by the core. A known length of 8 MiB or less is read whole and sent combined; anything else is read in chunks of at most 64 KiB under the credit the server grants. The `setSource` header of a chunked upload is sent when the source is opened, so sources keep the order they were called in; chunks go one upload at a time (and for a group one member at a time, in member order), because a chunk frame names no upload.
  - The failure table below is a pure function of the failure and the state. For the exchange and the upgrade, `429` and `5xx` are retried, the `401` and `403` of the upgrade get one retry, and any other status is terminal, the `401` and `403` of the exchange included: a status the table does not list takes the refusal row of its stage. Any other close, and a drop with no close frame, is retried with backoff. `1000 idle` leaves the Pipeline idle only when nothing is open or pending.
  - The shell stamps, the core drops what is stale. The state counts connects in an epoch that goes up whenever the step asks for one. The shell stamps every input about a socket or a connect attempt (an `Opened`, a failure, a message, a frame it could not decode, an exchange, the start of a wait for a frame, the bytes it read for an upload, the failure of the caller's stream) with the epoch of the connect that made it, taken from the object that produced it and never from the current state. The core drops an input with another epoch, and an `Opened` it does not want (the Pipeline stopped waiting, or a socket is open already) gets no `Accept`, so the shell closes that socket. The core owns its timers: it asks the shell to start one and to cancel it, keeps the ones it armed in the state, and ignores an elapsed one it no longer holds, so the shell only runs them. The core ignores a message or an upload answer when no socket is open. A read request carries the epoch and a token (which upload; a source sent again gets a new one), and the shell echoes both in its answer, so a read that was in flight when the source was sent again is not credited to the new send, and its failure is not charged to it either. When the shell flushes `quit` it does so before it closes the socket.
  - Every reconnect closes the old socket first (an output of its own), and `close()` closes it, cancels the backoff or abandons the connect in flight, and makes every later command fail with `closed`. A socket that opens after `close()` is closed again.
  - A Job ends once, and the step decides how, in this order. A caller's `cancel()` wins: the Job ends with `end` reason `stopped` and no error, whatever else happens to the source, in whichever order. Otherwise the failure of the caller's own upload stream (it failed to open or to read) ends it with that failure, not with an Error kind: the failure is the caller's, and a retry would hit it again. Otherwise the cause ends it: an Error, or normally when the server ended it. The step stops such a source on the wire (a whole-read upload, whose `setSource` was never sent, ends at once instead), and the `end` its Job receives has reason `stopped` whatever reason the server gave. `close()` is the exception: it ends every Job without an `end`, normally, or with the stream's failure if it had one. Such a source is never sent again: after a reconnect, when the server ends or refuses it for any reason, or when the give-up limit or a terminal failure meets it, it ends in this way. The step's `CloseJob` output carries the outcome and the shell only completes the Job with it.
  - A `setPop` that fails or is refused while no pop has ever applied leaves other commands failing until a `setPop` works.
- `parseRetryAfter(value, now) → delay | none`, the hint of a `Retry-After` header. The value is delta-seconds (a non-negative integer) or an IMF-fixdate (`Thu, 01 Jan 2026 00:01:30 GMT`), which is the time from `now` until then, and no wait when that is not later. Surrounding spaces and tabs are ignored. The date must be exactly as RFC 9110 writes it: case-sensitive names and `GMT`, a two-digit day, the right weekday. Any other value (an ISO date, an obsolete date format, a zone other than GMT, any other spelling of an IMF-fixdate), and a missing header, is no hint: the caller still backs off. The result is not capped here, the cap is in `backoff`; only a value too large for the host's duration type is clamped to a duration it can still compute with (C# uses half the largest `TimeSpan`); any value past the backoff cap behaves the same.
- `backoff(attempt, random, floor, immediate, settings) → delay`, the delay before a reconnect (see "Supervision"). The ceiling is the initial delay doubled `attempt` times, up to the cap, and the delay is the ceiling times `random`, which is clamped to [0, 1]. A `floor` (the `Retry-After`, if any) raises the delay to the floor, but never past the cap. `immediate` gives no delay at attempt 0 and has no effect after it. `settings` holds the initial delay and the cap.
- `configFromEnvironment(map) → Config | invalid_config`. Precedence: explicit argument, then `EYEPOP_URL` and `EYEPOP_AUTH_URL`, then the `EYEPOP_ENV` row, then `production`. `EYEPOP_API_KEY` is the only credential variable; `EYEPOP_ACCOUNT_UUID` supplies `accountUuid`, written as hyphenated or as 32 hex digits and held as the 32 hex digits the exchange takes; any other form (braces, parentheses, surrounding whitespace) is refused. A variable or explicit argument that is empty or only whitespace counts as unset; any other value is used as it is, never trimmed, so a URL with surrounding whitespace is refused. A URL holding user info is refused, and an unknown `EYEPOP_ENV` is refused without echoing its value. An environment with an auth URL and no API key is `invalid_config`: `Anonymous` is only for a row with no auth URL, such as `local`.

## Shell

**`connect(config, pop) → Pipeline`**: exchanges the API key for a token when `auth` is `Exchange`, opens the socket with subprotocol `eyepop.v1` and `Authorization: Bearer <token>`, and sets the pop. It retries as described in "Supervision", and fails if the pop fails; the shell then calls `close()`, so the failed attempt leaves no socket or timer behind. The token is a value, `{jwt, expiresAt}`, never cached or shared between Pipelines.

**Pipeline**: one pop and its sources, over one socket at a time.
- `id`: made by the SDK when the Pipeline opens. It stays the same across reconnects.
- `setSource(source) → Job`: returns the Job at once, without waiting for the server. The server may answer late, behind its queue or a resolving `setPop`. A refusal such as `queue_full` or `live_source_open` arrives as the Job failing with `command_rejected`, so every outcome of a source goes through its Job.
- `setPop(pop)`: sent in order like any command, and completes when the server answers `result`. It changes the pop in place, under the sources already running or queued. If it fails, the Pipeline keeps the last pop that applied.
- `getGraph(format, verbose?) → graph`: the server's answer, as raw JSON.
- `ping()`: completes when the server answers `pong`.
- `status()`: the Pipeline `id`, `state` (`connecting`, `open`, `backingOff`, `idle`, `closed`), the number of reconnects (every attempt that followed a failure, failed attempts included), the last Error, and the number of malformed frames with the last one. It is a projection of the core's state: the shell keeps no counter of its own.
- `close()`: sends `quit` and stops reconnecting.

**Job**: the handle of one Source.
- `id`: chosen by the SDK, numbered per Pipeline, and unique for the Pipeline's life. A caller never passes one.
- `messages()`: that source's `start`, `prediction`, `dropped`, `usage` and `end`, and the Pipeline's `reconnecting` and `reconnected`.
- `predictions()`: every prediction of the source, selected ones included, each as a Prediction. A Prediction whose typed fields could not be read still arrives, with only its JSON object. Skip a selected one when counting frames. It is a filtered view of `messages()`: it ends when the Job ends, and fails after the last prediction when the Job ends with an Error or with `end` reason `error`. For `end` reason `error` the failure is `command_rejected` with the `end` message's text and the error `end_error`. That is this view's rule alone: `messages()` delivers the `end` as an ordinary message and the Job ends normally, so the core never sees it.

A Job has one reader. The first call of `messages()` or `predictions()` takes it, and any later call of either fails, in the language's own way for a misuse rather than as an Error kind. Two readers of one buffer would each see only part of it.
- `cancel()`: sends `stopSource`; the Job ends with `end` reason `stopped` (the order of endings is in "Pure core"). A source the server has not seen yet (a whole-read upload, whose `setSource` is sent with its bytes) sends nothing and ends at once.

A Job is a pure demux of the socket's messages by source `id`. The Pipeline has no public message stream, so there is no stream a caller can forget to read. A command's answer completes that command, the Pipeline's own events go to `status()` and to every open Job, and an `error` with no `id` goes to `status()`. Results are read with the language's native asynchronous iteration. There is no call that returns one result at a time until it returns nothing.

## Sources and ordering

The SDK sends every command as it is called and keeps no queue and no ordering policy of its own. The pipeline owns the source queue. The SDK remembers only the pop and the sources that have not ended, to send them again after a reconnect.
- Sources run in the order the pipeline queues them. A second `setSource` does not clear the first: both Jobs run. To end one, call `cancel()` on its Job.
- A Pipeline holds at most 256 open sources. The 257th is refused with `queue_full`.
- A live source cannot queue behind another live source of the same socket: it is refused with `live_source_open`. Cancel the first, or open another Pipeline.
- Each answer and message carries the source `id`, so a Job reads only its own. Across Jobs the SDK promises no order beyond the pipeline's queue order; sorting out results across sources is the caller's job.
- `setPop` is sent in order. While it applies, the server holds later `setSource` commands in order and sends them once the pop is in. A pop that fails to resolve is a refused command; a pop that fails to apply closes the socket with `1011 pipeline_stopped`. Either one fails that `setPop` only (see "Supervision").

## Uploads

A known length of 8 MiB or less goes as one combined message. Anything else is chunked under the server's credit in 64 KiB frames, one upload at a time, and the SDK sends `uploaded` after the last chunk. The caller never sees `send`, `credit` or `uploaded`. Credit arrives through the reader, so an upload moves only while its Job (or a command) is being pulled. The SDK closes a source's stream when its Job ends, when its socket is replaced and when the Pipeline closes. If the caller's own stream fails to open or read, the SDK stops that source and its Job ends with that failure, not with an Error kind (see "Pure core" for how a Job ends). A file path is a per-language helper that builds the stream, not part of this contract.

## Backpressure and closing

The Pipeline reads the socket only while a consumer pulls from a Job (from its first read until it ends) or a command waits for its answer. Each Job has a buffer of 256 messages; when one is full the reader waits, even if another Job is being read, so the pressure reaches the server, which drops predictions for live sources and closes with `1008 slow_client` after its write timeout for the others. The SDK drops nothing itself. The limit is on what the reader adds: the Pipeline's own `reconnecting` and `reconnected` messages can take a buffer a few past it. A Job whose reader has stopped (the enumeration ended early, or the Job was disposed) is abandoned: it buffers nothing more, so it no longer holds up the others. A Job that was only cancelled is still read to its end. Consume every Job you open: one stalled Job holds up the others. A Pipeline nobody reads does not notice its socket closing until the next read or command.

`close()` ends every Job's `messages()` normally, and only `close()` ends a Pipeline. It flushes `quit` before it closes the socket, for at most 5 s, so a server that stopped reading cannot hold `close()` forever. A `1000 idle` close leaves the Pipeline idle: the next command opens a new socket. Every other close goes through "Supervision". A close it cannot retry is an error of kind `closed` with its `closeCode` and reason, and every Job in flight receives it.

## Supervision

A Pipeline outlives its socket ([ADR 0006](adr/0006-the-pipeline-supervises-its-socket.md)). The pipeline API keeps nothing between sockets, so a reconnect is always a new socket running a new pipeline. While a live source is open, the Pipeline reconnects for as long as it is open, and the caller bounds it with cancellation or `close()`. When the Pipeline has failed to reconnect for 15 minutes (a setting), the Job of every finite source ends with the last Error. A Pipeline with no live source left then stops reconnecting and goes idle. A terminal failure ends the Jobs it affects and reaches the caller, but never ends the Pipeline: from idle, the next command opens a new socket.

A reconnect:
1. closes the old socket fully; no message from it is delivered after this;
2. exchanges the key again if the core says so: when the token has less than 60 s left, when there is none, or when a failure demands it. The shell tells the core when a token expires and keeps the token to itself;
3. opens a new socket and sends `setPop` with the current pop;
4. sends again every command that never got an answer (a `setPop`, `getGraph` or `ping` in flight);
5. sends `setSource` again for every source whose `end` has not arrived, in the original order and with the original ids.

Every Job in flight receives `reconnecting` before the attempt and `reconnected` after it. A resent `Url` or `Asset` source starts again at its first frame, and its Job delivers those frames' predictions again. The SDK does not filter them.

Backoff is exponential with full jitter. It starts at 1 s, is capped at 60 s, and resets after 30 s without a failure. A `Retry-After` is a floor, capped at the backoff cap so a hostile or mistaken header cannot stall a Pipeline. The series of failures that backoff and the give-up limit count ends only after the socket has stayed healthy for 30 s: a socket that opens and fails again within that time continues it. A reconnect at once (`credential_expired`, the first `401` on an upgrade) is for the first failure of a series; later ones back off. All three values are settings with these defaults. Every duration the core measures (the liveness window, the 30 s healthy period, the give-up limit) is read from a monotonic clock that the shell passes in beside the wall clock, so a jump of the wall clock cannot fail a healthy socket; only when a token expires is a wall-clock time. On some platforms a monotonic clock stops while the machine sleeps, so the liveness window counts only time awake: a socket that died during a sleep is found dead up to one window after the machine wakes.

| Failure | What the Pipeline does |
|---|---|
| The exchange cannot connect, times out, or answers `429` or `5xx` | Retries the exchange with backoff, waiting at least its `Retry-After` |
| The exchange answers any other status, such as `401`, `403`, `400` or `404` | Terminal `exchange_failed` |
| The upgrade cannot connect, is reset, or times out | Reconnects with backoff |
| The upgrade answers `429` or `5xx` (a `503` is `overloaded`, `pipeline_start_failed` or `shutting_down`) | Waits at least its `Retry-After`, then reconnects with backoff |
| The upgrade answers `401` or `403` | Exchanges again and retries once, whatever its `Retry-After` says: at once if this is the first failure of the series, with backoff otherwise; a second refusal is terminal `upgrade_refused`. If that exchange fails and is retried, the retry still exchanges: the new token is owed until one arrives |
| The upgrade answers any other status, such as `400` or `404` | Terminal `upgrade_refused` |
| A refused `setPop`, or close `1011 pipeline_stopped` while a `setPop` is pending | That `setPop` fails with `command_rejected` or `closed` and is not retried. The Pipeline keeps the last pop that applied, and reconnects with it if the socket closed |
| The same failure for the `setPop` a reconnect sends | Every open Job ends with the error and the Pipeline goes idle. A `setPop` with a pop that works brings it back |
| Close `1001`; close `1011` with any other reason or with no `setPop` pending; close `1008` `slow_client` or `client_gone`; a drop with no close frame | Reconnects with backoff |
| A transport or a stream throws what it should not (a bug) | Reconnects with backoff |
| Close `1000` `idle` | Leaves the Pipeline idle when nothing is open or pending; otherwise reconnects with backoff |
| Close `1008 credential_expired` | Exchanges again and reconnects at once |
| Close `1008` `unexpected_bytes` or `credit_exceeded` | Terminal `closed`: the SDK broke the upload protocol, and a resend would break it again |
| An inbound message over 64 MiB | The SDK closes the socket with `1009 message_too_big`; terminal `closed` with `closeCode` 1009, because the same message would arrive again |
| No message for longer than the liveness window (default 60 s) | Treats the socket as dead, closes it and reconnects. Half-way through the window the SDK sends a `ping` of its own, because a client socket answers the server's pings inside the transport and never shows them; any message after it, the `pong` included, counts. Only time spent reading counts: the shell tells the core when it starts to wait for a frame, after its demand gate, and any frame stops the clock. A frame that arrives at the very moment the window closes is dropped with the socket |
| `error` `overloaded` for a `setSource` | Sends that source again with backoff |
| Any other `error` for a command, such as `queue_full` or `live_source_open` | Terminal `command_rejected` for that command; the socket stays open |
| `end` with reason `eos` or `error` on a live source | Sends that source again with backoff |
| `end` on a finite source | The Job ends |
| `error` `overloaded` for a finite source, still refused after the give-up window | The Job ends with `command_rejected` and error `overloaded` |

## Known limits

- An inbound message may be at most 64 MiB. The limit is fixed in the C# SDK; it is not a setting.
- A socket that does not open within 30 s counts as failed and is retried with backoff.

## Naming

Names are the wire names (above). A language changes casing only. Two types are renamed: the `prediction` message is `PredictionMessage` because `Prediction` names the typed value, and the `error` message is `ErrorMessage` because Error names the SDK's own failure. In C# that failure is `EyePopException` with a `Kind`. The C# shell is `Pipeline.ConnectAsync(config, pop, ct)`; `SetSource` returns the `Job` without awaiting; `SetPopAsync`, `GetGraphAsync`, `PingAsync` and `CloseAsync` take a `CancellationToken`; `Status()` returns a `PipelineStatus`; `Job.Messages()` and `Job.Predictions()` are `IAsyncEnumerable` and a second call throws `InvalidOperationException`; `Job.Cancel()` is synchronous. `Pipeline` and `Job` are `IAsyncDisposable`: disposing a Pipeline is `close()`, disposing a Job is `cancel()`. Three more C# names differ: the public Message union is the generated `JobMessage` (C# cannot add `Reconnecting` and `Reconnected` to a generated type's base, so they derive from it by hand and write their JSON through the generated `ReconnectingMessage` and `ReconnectedMessage`), `Environment` is `EyePopEnvironment` (it would hide `System.Environment`), and a Source is `Source(Media, options)` where `Media` is `Url`, `Asset`, `Upload` or `Group`, so a group member has no options of its own. Types that carry a discriminator are unions in the language's own way: sealed hierarchy or `JsonPolymorphic` in C# for the public unions, tagged enum in Rust, interface plus concrete types in Go, discriminated union in TypeScript and Python.

## Protocol schema and tests

- `protocol/` holds JSON Schema 2020-12 for every command, message, `Source`, `Pop`, `Ability`, `Camera` and `Prediction`, with a `const` discriminator on `type`. Types are generated from it ([ADR 0003](adr/0003-one-in-repo-generator-writes-the-protocol-types.md)).
- One list in `protocol/` names the public types: `Pop`, `Ability`, `Camera`, `Roi`, `ComponentParams`, `Prediction` and the Message types above. Every generator applies it: the rest is `internal` in C#, has a leading `_` in Python, a lowercase name in Go and is `pub(crate)` in Rust; a TypeScript generator will not export it. Commands, including `setSource` and its `mode`, are internal. The generated public union is `jobMessage` (the five Job messages), the base of the public `Message`, which adds `reconnecting` and `reconnected` by hand; their schemas, `reconnectingMessage` and `reconnectedMessage`, are in no union and not on the list, so the generated types are internal and each SDK builds its public messages over them. The generated `message`, which holds everything the server sends, is internal and only the decoder uses it (in C#, its variants implement an internal `IMessage`). A public type never holds or has as a variant an internal one, and generation fails if it does.
- The binary upload frames are not JSON, so `protocol/examples/uploadFrames.json` states their layout as cases (header, media, whole frame) for every Language SDK's frame codec (the C# SDK replays it; the others have no frame builder yet). The header length counts bytes.
- The public Source values (`Url`, `Asset`, `Upload`, `Group` and their options) are written by hand over the generated types, not generated from `setSource`.
- The rules of the pure functions are data in `protocol/examples/`, written by hand, and every Language SDK with a core replays them ([ADR 0007](adr/0007-behaviour-of-the-pure-core-is-authored-fixtures-every-sdk-replays.md)): `retryAfter.json` for `parseRetryAfter`, `backoff.json` for `backoff`, `config.json` for `configFromEnvironment` and `classify.json` for the failure table, as the verdict on a failure given whether a `setPop` is pending, whether the upgrade was already retried and whether anything is open or pending. `scenarios.json` replays the `step` function as step transcripts: the rows of the failure table that a step decides, the order of a reconnect, what is stale, how a Job ends, the give-up limit and liveness. A rule of one of these functions is added there as a case, not as a test in one language only.
- Unit tests of the pure core use a fake transport and never call a real environment.
- Integration tests run against real staging through a separate private test repository. Each run validates the pipeline's messages against `protocol/` ([ADR 0005](adr/0005-integration-tests-run-on-real-staging.md)).
