# The Language SDK interface: the pipeline socket

The public interface of every Language SDK, written once and without a language. The wire contract is the pipeline API's socket contract; the machine-readable form is `protocol/`.

A language renders this with its own casing (`getGraph`, `GetGraphAsync`, `get_graph`) and its own failure idiom. It adds no concept, and it omits none.

## Scope

The pipeline API's WebSocket, `GET /api/v1/pipeline`, and the one HTTP call that gets a token for it. Out of v1: the one-image `POST`, the Data API, WHIP commands, socket pooling.

## Values

All values are immutable. A value that holds a raw JSON field exposes it unchanged.

**Config**: what a Pipeline needs, built once by `configFromEnvironment` and passed in.
- `pipelineUrl`, the pipeline API root.
- `auth`, either `Exchange{authUrl, apiKey}` or `Anonymous`.
- `accountUuid`, optional, sent on the exchange (as 32 hex digits, no hyphens: the auth service refuses the hyphenated form with 403) so the token carries the account claim. A token without it runs the socket unbilled.

Construction refuses what cannot work: an `Exchange` without an API key, an API key without an auth URL, plain `http` to a host that is not loopback (`localhost`, `127.0.0.0/8` or `::1`). A Source is refused the same way: a blank `Url` address or `Asset` uuid, an `Upload` without content, a `Group` that is null, empty or holds a null member, and null media. Each is an invalid-config error. Nothing downstream re-checks.

**Environment**: a named row of `{pipelineUrl, authUrl}`.

| name | pipelineUrl | authUrl |
|---|---|---|
| `production` (default) | `https://pipeline.eyepop.ai` | `https://compute.eyepop.ai` |
| `local` | `http://127.0.0.1:9002` | none, so `Anonymous` |

For any other deployment, set both `EYEPOP_URL` and `EYEPOP_AUTH_URL`: with only `EYEPOP_URL`, the key is still exchanged at the production auth URL.

**Ability**: a name or alias (`eyepop.person:latest`) or a uuid, plus `params`.

**Pop**: `components`, and optionally `defaults`, `postTransform`, `depthMap`. An inference component holds an Ability. Component kinds not yet typed are raw JSON. `ability(name, params)` builds a Pop of one inference component.

**Source**: one of `Url`, `Asset`, `Upload{contentType, content}`, `Group{members}`, with the options the socket takes: `params`, `roi`, `camera`, `fps`, `live`. There is no `mode` option: the SDK never sends one, and the pipeline applies its default (queue). A group member is a `Url` or an `Upload`, in the order the ability sees them. `content` is bytes, or a function that opens a new byte stream, with an optional known length. A stream that can be read only once is not accepted, because a reconnect sends the upload again.

**Message**: a tagged union of what a Run delivers: `start`, `prediction`, `dropped`, `usage`, `end`, and three messages the Pipeline adds and the server never sends, `queued` (with `position` and `waiting`), `reconnecting` (with `cause`, an Error, `attempt` and `delay`) and `reconnected`; `protocol/` has a schema for each, in no union, so a server cannot send them. A source ending with `end` reason `error` is an ordinary message. The server's other messages (`result`, `send`, `credit`, `done`, `pong`, `error`) are internal: the SDK acts on them and the caller never sees them.

**Prediction**: what the pipeline reports for one processed frame, built from the `prediction` object of a `prediction` message. The pipeline sends prediction format v4 on the socket, so the legacy keys of v1 (`classId`, per-object `id`, `traceId`) are not typed. Every field is optional. Nested values are typed: `objects` (which nest), `classes`, `texts`, `keyPoints`, `meshes`, `depth`, `mask`, `track_events`, `tokens` (each entry holds the raw model token ids, which the SDK does not decode). `details` stays raw JSON, `raw` and `features` are not named fields and are reachable only in the original JSON object, and base64 values (`depth.values`, `depth.world`, `mask.bitmap`, `mask.world`) stay strings. `depth.semantic` is an open string. The original JSON object is kept unchanged beside the typed fields, and the `prediction` message keeps it too. A value the typed fields cannot hold leaves them all empty and the JSON object intact: the fallback is all-or-nothing, so one bad `objects[3].x` leaves `objects[0..2]` unread too, and encoding such a Prediction writes it without every member the schema names, while the JSON object keeps them all. `embeddings`, `motions`, `source_url`, `source_type`, `system_timestamp` and `offset_duration` are not typed fields: they stay in the JSON object. A selected prediction (`selected` is true) describes an earlier frame and arrives after later ones. The schema is `protocol/schema/prediction.json`, shared by every surface that reports a prediction.

**Error**: `kind`, plus `status`, `closeCode`, `error` and `message` where they apply. Kinds: `invalid_config`, `exchange_failed`, `connection_failed`, `upgrade_refused`, `command_rejected`, `closed`. A command the server refuses is `command_rejected`, with the server's code in `error`, for example `queue_full` or `live_source_open`. An error never holds the API key or a token. The caller receives an Error only when a retry would fail the same way. A failure a retry can fix is the `cause` of a `reconnecting` message instead (see "Supervision").

## Config from the environment

`configFromEnvironment(map) → Config | invalid_config`. Precedence: explicit argument, then `EYEPOP_URL` and `EYEPOP_AUTH_URL`, then the `EYEPOP_ENV` row, then `production`. `EYEPOP_API_KEY` is the only credential variable; `EYEPOP_ACCOUNT_UUID` supplies `accountUuid`, written as hyphenated or as 32 hex digits and held as the 32 hex digits the exchange takes; any other form (braces, parentheses, surrounding whitespace) is refused. A variable or explicit argument that is empty or only whitespace counts as unset; any other value is used as it is, never trimmed, so a URL with surrounding whitespace is refused. A URL holding user info is refused, and an unknown `EYEPOP_ENV` is refused without echoing its value. An environment with an auth URL and no API key is `invalid_config`: `Anonymous` is only for a row with no auth URL, such as `local`.

## Shell

**`connect(config, pop) → Pipeline`**: exchanges the API key for a token when `auth` is `Exchange`, opens the socket with subprotocol `eyepop.v1` and `Authorization: Bearer <token>`, and sets the pop. It retries as described in "Supervision", and fails if the pop fails; the shell then calls `close()`, so the failed attempt leaves no socket or timer behind. The token is a value, `{jwt, expiresAt}`, never cached or shared between Pipelines.

**Pipeline**: a pop running on the server, and the sources run through it, over one socket at a time.
- `id`: made by the SDK when the Pipeline opens. It stays the same across reconnects.
- `run(source) → Run`: runs the pipeline over the source; on the wire it is a `setSource`. It returns the Run at once, without waiting for the server. The server may answer late, behind its queue or a resolving `setPop`. A refusal such as `live_source_open` arrives as the Run failing with `command_rejected`, so every outcome of a source goes through its Run. A `queue_full` refusal does not fail the Run: the source waits (see "Sources and ordering").
- `setPop(pop)`: sent in order like any command, and completes when the server answers `result`. It changes the pop in place, under the sources already running or queued. If it fails, the Pipeline keeps the last pop that applied.
- `getGraph(format, verbose?) → graph`: the server's answer, as raw JSON.
- `ping()`: completes when the server answers `pong`.
- `status()`: the Pipeline `id`, `state` (`connecting`, `open`, `backingOff`, `idle`, `closed`), the number of reconnects (every attempt that followed a failure, failed attempts included), the number of sources waiting for room, the latest Error (the cause of a reconnect, even when no source is open, a Run's closing error, or a failed command), and the number of malformed frames with the last one.
- `close()`: ends the Pipeline; see "Backpressure and closing". After it, every later command fails with `closed`, and every command still pending fails with `closed` too.
- A command given while no socket is open is kept and sent when one opens. After a refused `setPop` while no pop is held, later commands fail at once with that error until a `setPop` succeeds.
- A message whose `type` the SDK does not know is ignored, so a newer server does not break an older SDK. A frame that is not JSON, or a known message missing required fields, is skipped and counted as a malformed frame in `status()`, with the last one; the socket stays open.

**Run**: one run of the Pipeline over one Source, and its handle.
- `id`: chosen by the SDK, numbered per Pipeline, and unique for the Pipeline's life. A caller never passes one.
- `messages()`: that source's `start`, `prediction`, `dropped`, `usage` and `end`, its own `queued`, and the Pipeline's `reconnecting` and `reconnected`.
- iterating the Run, with the language's native asynchronous iteration, yields every prediction of the source, selected ones included, each as a Prediction. There is no separate call for it. A Prediction whose typed fields could not be read still arrives, with only its JSON object. Skip a selected one when counting frames. It is a filtered view of `messages()`: it ends when the Run ends, and fails after the last prediction when the Run ends with an Error or with `end` reason `error`. For `end` reason `error` the failure is `command_rejected` with the `end` message's text and the error `end_error`. That is this view's rule alone: `messages()` delivers the `end` as an ordinary message and the Run ends normally.

A Run has one reader. The first iteration or call of `messages()` takes it, and any later one fails, in the language's own way for a misuse rather than as an Error kind. Two readers of one buffer would each see only part of it.
- `cancel()`: sends `stopSource`; the Run ends with `end` reason `stopped`, whatever else happens to the source. A source the server holds no copy of (a whole-read upload, whose `setSource` is sent with its bytes; a source waiting to be sent again; a source in the waiting list; any source while no socket is open) sends nothing, ends at once, and its wait for a resend is cancelled.

A Run is a pure demux of the socket's messages by source `id`. The Pipeline has no public message stream, so there is no stream a caller can forget to read. A command's answer completes that command, the Pipeline's own events go to `status()` and to every open Run, and an `error` with no `id` goes to `status()`. Results are read with the language's native asynchronous iteration. There is no call that returns one result at a time until it returns nothing.

## Sources and ordering

The SDK sends every command as it is called and keeps no ordering policy of its own, except for a `setSource` the server refuses for lack of room, which waits (below). The pipeline owns the source queue. The SDK remembers the pop, the sources that have not ended, to send them again after a reconnect, and the waiting list.
- Sources run in the order the pipeline queues them. A second `run` does not clear the first: both sources run. To end one, call `cancel()` on its Run.
- A socket holds at most 256 open sources, and the server refuses one more with `queue_full`. A `setSource` that is refused that way, or that is set while others are waiting, waits in the Pipeline's waiting list instead of failing its Run:
  - The list is first in, first out, and its Run gets a `queued` message, with its `position` (1 is the head) and the number `waiting`, when the source starts to wait (again, if a resent source goes back to the list). Later changes of position are not sent; `status()` reports the number waiting.
  - A source set while the list is empty is sent at once and waits only if the server refuses it. A source set while the list is not empty joins the tail and is not sent.
  - When a slot may be free (one of the Pipeline's Runs ends, or the backoff timer runs out) only the head is sent. The next is sent after the head's `result`, so a refused head is not overtaken by a later source. The backoff is the one of "Supervision", and starts again when the head is accepted.
  - The list holds at most 256 sources (a setting). A source set while it is full ends at once with `command_rejected`, error `queue_full`.
  - A finite waiting source ends with `command_rejected`, error `queue_full`, after 15 minutes (a setting) in which the head was not accepted. Time spent reconnecting counts, as it does for the give-up limit. Each time the head is accepted the clock of the others starts again. A live source waits without a bound: bound it with `cancel()` or `close()`.
  - After a reconnect the sources that were on the server are sent again in their original order, and the waiting ones stay in the list. A resent source that the server had accepted before and now refuses with `queue_full` goes back to the head, in its original order, ahead of those that were waiting, even if that takes the list past 256. A source the server never accepted, however often it was sent, joins the tail and obeys the limit like a new one.
  - A source that preempts the queue (mode `preempt`) is sent at once and ends every waiting source with `end` reason `preempted`. There is no public option for it yet.
  - Only `setSource` waits. `getGraph` and the WHIP commands fail with `queue_full`.
- A live source cannot queue behind another live source of the same socket: it is refused with `live_source_open`. Cancel the first, or open another Pipeline.
- Each answer and message carries the source `id`, so a Run reads only its own. Across Runs the SDK promises no order beyond the pipeline's queue order; sorting out results across sources is the caller's job.
- `setPop` is sent in order. While it applies, the server holds later `setSource` commands in order and sends them once the pop is in. A pop that fails to resolve is a refused command; a pop that fails to apply closes the socket with `1011 pipeline_stopped`. Either one fails that `setPop` only (see "Supervision").

## Uploads

An upload with a known length of 8 MiB or less goes as one combined message. Anything else, and every upload member of a group, is chunked under the server's credit in 64 KiB frames, one upload at a time, and the SDK sends `uploaded` after the last chunk. The caller never sees `send`, `credit` or `uploaded`. Credit arrives through the reader, so an upload moves only while its Run (or a command) is being pulled. The SDK closes a source's stream once it has read it to the end, if the stream throws, when the source's Run ends or is cancelled, and when its socket is replaced (a reconnect opens the stream again). It has closed every stream by the time close returns. If the caller's own stream fails to open or read, the SDK stops that source and its Run ends with that failure, not with an Error kind. A file path is a per-language helper that builds the stream, not part of this contract.

## Backpressure and closing

The Pipeline reads the socket only while a consumer pulls from a Run (from its first read until it ends) or a command waits for its answer; a command whose caller cancelled no longer counts, and its late answer is ignored. Each Run has a buffer of 256 messages; when one is full the reader waits, even if another Run is being read, so the pressure reaches the server, which drops predictions for live sources and closes with `1008 slow_client` after its write timeout for the others. The SDK drops nothing itself. The limit is on what the reader adds: the Pipeline's own `queued`, `reconnecting` and `reconnected` messages can take a buffer a few past it. A Run whose reader has stopped (the enumeration ended early, or the Run was disposed) is cancelled and abandoned: its source stops, and it buffers nothing more, so it no longer holds up the others. A loop that breaks therefore leaves no source running on the server. A Run that was only cancelled is still read to its end. Consume every Run you open: one stalled Run holds up the others. A Pipeline nobody reads does not notice its socket closing until the next read or command.

`close()` ends every Run's `messages()` normally, and only `close()` ends a Pipeline. It flushes `quit` before it closes the socket, for at most 5 s, so a server that stopped reading cannot hold `close()` forever. A `1000 idle` close leaves the Pipeline idle: the next command opens a new socket. Every other close goes through "Supervision". A close it cannot retry is an error of kind `closed` with its `closeCode` and reason, and every Run in flight receives it.

## Supervision

A Pipeline outlives its socket. The pipeline API keeps nothing between sockets, so a reconnect is always a new socket running a new pipeline. While a live source is open, the Pipeline reconnects for as long as it is open, and the caller bounds it with cancellation or `close()`. When the Pipeline has failed to reconnect for 15 minutes (a setting), the Run of every finite source ends with the last Error. A Pipeline with no live source left then stops reconnecting and goes idle. A terminal failure ends the Runs it affects and reaches the caller, but never ends the Pipeline: from idle, the next command opens a new socket.

A reconnect whose delay is 0 opens its socket at once, with no timer and no `backoff` phase; a longer one arms a timer (`backoff`) and the Pipeline waits for it in `backingOff`.

A reconnect:
1. closes the old socket fully; no message from it is delivered after this;
2. exchanges the key again when the token has less than 60 s left, when there is none, or when a failure demands it. A token response whose `expires_in` is missing, under one second or beyond what a timestamp holds is a bad token response, like a body that is not a token;
3. opens a new socket and sends `setPop` with the current pop;
4. sends again every command that never got an answer (a `setPop`, `getGraph` or `ping` in flight);
5. sends `setSource` again for every source whose `end` has not arrived, in the original order, with the original ids and options (a live source is sent live, a finite one is not marked live).

Every Run in flight receives `reconnecting` after the old socket is closed and before the attempt, and `reconnected` after the frames the reconnect sends. A connect the Pipeline starts from idle (the first one, or the one a command opens after a terminal failure, a give-up or a `1000 idle` close) delivers no `reconnected`: only a reconnect does. A resent `Url` or `Asset` source starts again at its first frame, and its Run delivers those frames' predictions again. The SDK does not filter them.

Backoff is exponential with full jitter. It starts at 1 s, is capped at 60 s, and resets after 30 s without a failure. A `Retry-After` (delta-seconds or an RFC 9110 IMF-fixdate such as `Thu, 01 Jan 2026 00:01:30 GMT`; any other value, other date formats included, is ignored) is a floor, capped at the backoff cap so a hostile or mistaken header cannot stall a Pipeline. The series of failures that backoff and the give-up limit count ends only after the socket has stayed healthy for 30 s: a socket that opens and fails again within that time continues it. A reconnect at once (`credential_expired`, the first `401` on an upgrade) is for the first failure of a series; later ones back off. All three values are settings with these defaults. Durations are measured on a monotonic clock, so a jump of the wall clock cannot fail a healthy socket. On some platforms a monotonic clock stops while the machine sleeps, so the liveness window counts only time awake: a socket that died during a sleep is found dead up to one window after the machine wakes.

| Failure | What the Pipeline does |
|---|---|
| The exchange cannot connect, times out, or answers `429` or `5xx` | Retries the exchange with backoff, waiting at least its `Retry-After` |
| The exchange answers any other status, such as `401`, `403`, `400` or `404` | Terminal `exchange_failed` |
| The upgrade cannot connect, is reset, or times out | Reconnects with backoff |
| The upgrade answers `429` or `5xx` (a `503` is `overloaded`, `pipeline_start_failed` or `shutting_down`) | Waits at least its `Retry-After`, then reconnects with backoff |
| The upgrade answers `401` or `403` | Exchanges again and retries once, whatever its `Retry-After` says: at once if this is the first failure of the series, with backoff otherwise; a second refusal is terminal `upgrade_refused`. If that exchange fails and is retried, the retry still exchanges: the new token is owed until one arrives |
| The upgrade answers any other status, such as `400` or `404` | Terminal `upgrade_refused` |
| A refused `setPop`, or close `1011 pipeline_stopped` while a `setPop` is pending | That `setPop` fails with `command_rejected` or `closed` and is not retried. The Pipeline keeps the pop it holds, and reconnects with it if the socket closed |
| The same failure for the `setPop` a reconnect sends | Every open Run ends with the error and the Pipeline goes idle, holding no pop. A `setPop` with a pop that works brings it back |
| Close `1001`; close `1011` with any other reason or with no `setPop` pending; close `1008` `slow_client` or `client_gone`; a drop with no close frame | Reconnects with backoff |
| A transport or a stream throws what it should not (a bug) | Reconnects with backoff |
| Close `1000` `idle` | Leaves the Pipeline idle when nothing is open or pending; otherwise reconnects with backoff |
| Close `1008 credential_expired` | Exchanges again and reconnects at once |
| Close `1008` `unexpected_bytes` or `credit_exceeded` | Terminal `closed`: the SDK broke the upload protocol, and a resend would break it again |
| An inbound message over 64 MiB | The SDK closes the socket with `1009 message_too_big`; terminal `closed` with `closeCode` 1009, because the same message would arrive again; the limit is fixed, not a setting |
| No message for at least the liveness window (default 60 s) | Treats the socket as dead, closes it and reconnects. Half-way through the window the SDK sends a `ping` of its own, because a client socket answers the server's pings inside the transport and never shows them; any message after it, the `pong` included, counts. Only time spent waiting for the socket counts, not time the caller takes to read the previous message. |
| `error` `overloaded` for a `setSource` | Sends that source again with backoff |
| `error` `queue_full` for a `setSource` | The source waits in the waiting list and is sent when a slot may be free (see "Sources and ordering") |
| A `setSource` set while the waiting list is full, or a finite one that waited 15 minutes without progress | The Run ends with `command_rejected` and error `queue_full` |
| Any other `error` for a command, such as `live_source_open`, or `queue_full` for any command but `setSource` | Terminal `command_rejected` for that command; the socket stays open |
| `end` with reason `eos` or `error` on a live source | Sends that source again with backoff |
| `end` on a finite source | The Run ends |
| `error` `overloaded` for a finite source, still refused after the give-up window | The Run ends with `command_rejected` and error `overloaded` |

## Known limits

- A socket that does not open within 30 s counts as failed and is retried with backoff.

## Naming

Names are the wire names (above), written in each language's own convention. The wire mixes `classLabel` and `source_width`; both become `ClassLabel` and `SourceWidth` in C# and Go, and `class_label` and `source_width` in Python and Rust. Go writes initialisms in capitals (`TrackID`, `AssetUUID`, `URL`). Two types are renamed: the `prediction` message is `PredictionMessage` because `Prediction` names the typed value, and the `error` message is `ErrorMessage` because Error names the SDK's own failure. Types that carry a discriminator are unions in the language's own way.

## Protocol schema and tests

- `protocol/` holds JSON Schema 2020-12 for every command, message, `Source`, `Pop`, `Ability`, `Camera` and `Prediction`, with a `const` discriminator on `type`. Types are generated from it.
- One list in `protocol/` names the public types: `Pop`, `Ability`, `Camera`, `Roi`, `ComponentParams`, `Prediction` and the Message types above. Every generator applies it, and the rest is internal to the SDK. Commands, including `setSource` and its `mode`, are internal, and so is the generated `message`, which holds everything the server sends. The public `Message` adds `queued`, `reconnecting` and `reconnected` by hand. A public type never holds an internal one, and generation fails if it does.
- The binary upload frames are not JSON, so `protocol/examples/uploadFrames.json` states their layout as cases (header, media, whole frame) for every Language SDK's frame codec. Each frame starts with a kind byte: `0x01` chunk is `[0x01][media bytes]`, and `0x02` combined is `[0x02][header length: 4 bytes, big endian][header: a setSource command, UTF-8 JSON][media bytes]`. The header length counts bytes.
- The public Source values (`Url`, `Asset`, `Upload`, `Group` and their options) are written by hand over the generated types, not generated from `setSource`.
- Each SDK decides in a pure core, functions with no IO or clock, and does IO in a thin shell. The core's `step` function takes the state and one input (a command, a message, a timer, a failure) and returns the new state and the outputs the shell carries out.
- The rules of the pure functions (`parseRetryAfter`, `backoff`, `configFromEnvironment`, the failure table and `step`) are data in `protocol/examples/`, and every Language SDK replays them. A new rule is added there as a case, not as a test in one language only.
