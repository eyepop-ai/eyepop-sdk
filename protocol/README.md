# Pipeline socket protocol

JSON Schema (draft 2020-12) for the messages on the pipeline socket: `GET /api/v1/pipeline`, subprotocol `eyepop.v1`. Every Language SDK generates its wire types from it.

- Property and type names are the wire names. Languages rename them when they generate code.
- Every command and message pins `type` with `const`, so a generator can build a tagged union. `command.json` and `message.json` are the two unions.
- Every command has a non-empty string `id` chosen by the client. A server message echoes it.
- Commands and the `Pop`, `SourceDefaults`, `Camera` and `roi` values are closed. Server messages are open, so a field the server adds does not break a client.
- An `inference` component is typed (one of `ability` or `abilityUuid`, plus `params`). Any other component kind passes through as raw JSON.
- The `error` code is an open string. Clients accept codes they do not know.
- Wire values follow rules the schemas cannot state, defined once in `scripts/codegen/model.py` (`WIRE`, `WIRE_RULES`) and applied by every generated decoder, even where the schema alone would accept the value:
  - An `integer` is an int64: its exact decimal value is whole and lies from -2^63 to 2^63-1, however it is written (`1.0` and `1e3` are integers; `1.00000000000000001` and `1e19` are not). The schemas say only `integer`, and a `maximum` is not modelled.
  - A `number` is finite as a double: `1e400` is rejected.
  - `minLength` counts Unicode code points.
  - A value nests at most 64 levels (the message object is level 1). A union decoder returns `Unknown` with no fields for anything deeper.
  - When an object repeats a key, the last value wins.
  - A string or key holding a lone surrogate is not valid text. A union decoder returns `Unknown` keeping every field.

- `public.json` lists, by schema file name, the files whose types a caller of an SDK may see: the file's own type, its inline variants and the enums it declares. Every other type is internal in a language that has the notion; every generator applies it: `internal` in C#, a leading `_` in Python, a lowercase first letter in Go, `pub(crate)` in Rust. Nothing is added for you: a public type that holds, or has as a variant, a type from an unlisted file fails generation. A name that is not a schema fails too.
- `message` is the union the decoder reads, with every message the server sends, and it is internal. `jobMessage` is the public part of it: `start`, `prediction`, `dropped`, `usage` and `end`, which `task protocol:validate` checks to be a subset of `message`. It is the base type of the hand-written public `Message`, which adds `reconnecting` and `reconnected`. A variant may sit in both unions. In C#, where a public record cannot derive from an internal type, the variants of `message` implement an internal `IMessage` and `MessageWire.Decode` returns it.
- `prediction.json` is the `prediction` value: one frame in pipeline prediction format **v4**, the format the server requests on every `setSource` (v1 to v3 keys such as `classId`, per-object `id` and `traceId` are not typed). Every member is optional and unknown members are kept, so a newer pipeline never breaks an older SDK; names are the wire names, mixed snake_case and camelCase as sent. Every generated record keeps the JSON it was read from (`raw`), which is also where `raw`, `features` and anything else the schema does not name stay reachable. `tokens` and `details` entries are raw JSON objects, base64 values are strings, and `depth.semantic` is an open string. The v4 members the pipeline does not document for a frame (`embeddings`, `motions`, `source_url`, `source_type`, `system_timestamp`, `offset_duration`, which only the older SDKs type) are left out on purpose: they stay in the raw JSON. `source_width` and `source_height` are `integer` because the pipeline's own v4 document types them `int` (the older Python SDK says float, the public docs say number); the tolerant read covers a stray fraction. A `$ref` marked `"x-tolerant": true`, to an object with no required member, is read tolerantly: a value that cannot be read leaves that object empty with only its raw JSON, so the `prediction` message always decodes. The examples are written from the pipeline's documented format, not captured from a live pipeline.
- `reconnectingMessage.json` and `reconnectedMessage.json` are the two messages an SDK makes itself and a server never sends: a Job sees `reconnecting` (the `cause`, the `attempt` and the `delay` in milliseconds; `cause.kind` is an open string) before each reconnect attempt, and `reconnected` once the new socket is open. They are in no union, so `message` rejects them and no decoder reads them. They are not on `public.json`, because each language writes its own public `Reconnecting` and `Reconnected` (a cause is an SDK error, a delay a duration) and builds the JSON from the generated type; the types are named `ReconnectingMessage` and `ReconnectedMessage` so those names stay free.
- A variant's schema file need not be named for its `type` tag: `predictionMessage.json` and `errorMessage.json` hold the `prediction` and `error` messages, named so that `Prediction` and `Error` stay free for other types.

## Examples

`examples/valid` must pass and `examples/invalid` must fail. A file name starts with `command-` or `message-`, which picks the union it is checked against. `examples/invalid/expected.json` names where and by which keyword each invalid example fails.

`examples/sdk` holds the same for the two SDK-made messages, in `valid` and `invalid` with its own `expected.json`. A file name starts with `reconnecting-` or `reconnected-`, which picks the schema it is checked against. It is not part of `decoding.json`, since no decoder reads these messages. A Language SDK that builds them replays the valid examples: the message it builds writes the same JSON. `examples/invalid/message-reconnecting.json` and `message-reconnected.json` show that a server cannot send them.

`examples/decoding.json` is the conformance set every Language SDK replays through its generated decoder. It has one case per example file (`file`) plus edge cases written as JSON text (`name` and `text`). A case tagged with a `rule`, one of the `WIRE_RULES` keys (`integer`, `number`, `length`, `exactly one`, `depth`, `duplicate keys`, `unicode`), fails if a decoder does not apply that rule; a case that only relates to a rule (a number kept exact, say) is not tagged. `task protocol:test` fails on an unknown rule, and on a language that, for a tagged rule, has neither a case it replays (no `diverges` marker for it) nor markers on every case of that rule that are documented limits. `length` is the one exemption: every schema `minLength` is 1, so no case can fail under a wrong length unit, and each SDK's own test of code-point counting covers it (`task protocol:test` checks that the four still exist). A replay puts the rule in its failure message. Each case names its `union`, the `variant` it decodes to (a `type` tag, or `Unknown`), whether it encodes back `unchanged` (numbers compared by exact value), and optionally a number token the output `keeps`. A case whose decoder outcome differs from the schema states the `reason`: an invalid example decoders accept, or a schema-valid text case they reject, such as an integer beyond int64. `diverges` maps a language (`python`, `rust`, `go`, `csharp`) to why that SDK does not give the stated outcome: a known divergence still to fix, or a documented limit of its host JSON parser (the reason starts with "Documented limit"; any other reason is a divergence still to fix, and does not count as coverage of a rule). That SDK's replay fails if the case starts passing, so whoever fixes it removes the marker.

The edge cases cover integer forms and the int64 bounds (including the maximum written four other ways), a non-finite number, `number` fields holding decimals a double cannot hold, a duplicate key (also beside a U+FFFD or a lone surrogate), a lone surrogate, a character outside the Basic Multilingual Plane, and values nested 64, 65, 601 and 5001 levels deep. The Python replay reads text with `json.loads(text, parse_float=Decimal)`, which its decoders handle exactly; a Python caller also passes a `parse_constant` that raises, because `json.loads` accepts `NaN` and `Infinity`, and treats `ValueError` (also raised for an integer over 4,300 digits), `ArithmeticError` (`decimal.InvalidOperation` on an exponent such as `0e999999999999999999999`) and `RecursionError` (very deep nesting) from `json.loads` as text that is not a message. The cases serde_json rounds or refuses before the Rust decoder sees them, the lone surrogates Go's `encoding/json` replaces with U+FFFD, and the lone surrogates System.Text.Json writes back as U+FFFD, are documented limits; [ADR 0003](../docs/adr/0003-one-in-repo-generator-writes-the-protocol-types.md) lists them.

```sh
devbox run -- task protocol:check
```

## Behaviour fixtures

The rules of the SDK core that are pure functions are data here, written by hand, and every Language SDK with a core replays them ([ADR 0007](../docs/adr/0007-behaviour-of-the-pure-core-is-authored-fixtures-every-sdk-replays.md)). Each file is an array of cases. `examples/behavior.schema.json` is the schema of all of them, one `$defs` entry per file; it is under `examples/` because every file in `schema/` is generated.

| File | Function | Case |
|---|---|---|
| `examples/retryAfter.json` | `parseRetryAfter(value, now)` | `name`, `value` (a string or null), `now` (ISO 8601, UTC, `Z`), `delayMs` (an integer, or null for no hint) |
| `examples/backoff.json` | `backoff(attempt, random, floor, immediate, settings)` | `name`, `attempt`, `random`, `floorMs`?, `immediate`?, `settings`? (`initialMs`, `capMs`), `delayMs` |
| `examples/classify.json` | `classify(failure, facts)`, the verdict the failure table gives | `name`, `row` (the first cell of the table row in `docs/sdk-interface.md`, verbatim), `failure` (`kind` `exchange`, `upgrade`, `closed`, `unexpected` or `silent`, and `status`, `code`, `reason`, `retryAfterMs` where they apply), `facts`? (`popPending`, `upgradeRetried`, `hasWork`), `verdict` (`kind` `retry`, `terminal`, `idle` or `popStopped`, a `cause` of `kind`, `status`?, `closeCode`?, `error`?, and for `retry` `floorMs`?, `immediate`?, `forceExchange`?, `upgradeRetry`?) |
| `examples/scenarios.json` | `step(state, input, time, random)`, replayed as step transcripts (see Scenarios below) | `name`, `row`?, `after`?, `settings`?, `steps` (each `atMs`?, `wallJumpMs`?, `random`?, `row`?, `in`, `out`, `state`?) |
| `examples/config.json` | `configFromEnvironment(env, args)` | `name`, `env` (a map of strings), `args`? (`pipelineUrl`, `authUrl`, `apiKey`, `accountUuid`), then either `config` (`pipelineUrl`, `auth` as `{kind: exchange, authUrl, apiKey}` or `{kind: anonymous}`, `accountUuid`?) or `error` (`kind` `invalid_config`, `messageLacks`: values the message must not echo) |

Conventions:
- Every case has a `name` that is unique in its file. Durations are integer milliseconds. An absent flag is false and an absent value is null.
- A cause is compared by kind, status, close code and error, never by message text. A `classify` case covers a row of the table that the failure alone decides; the rows that a step decides (an `error` message for a command, an `end`, a `setPop` a reconnect sends) are named by scenarios. `tests/test_behavior_cases.py` checks that every first cell of the table is named by at least one `classify` case or scenario (`row` on a case, a scenario or a step) and that every name is a real row, and that each registered language replays every row live or has a "Documented limit" marker on all of the cases and scenarios that name it.
- A `random` value is a multiple of 1/8, so every language computes the same delay exactly.
- A URL is compared with one trailing `/` stripped, since a host library may or may not write the `/` of an empty path. An account uuid is hyphenated or 32 hex digits (either case in, 32 lowercase out), and every other form (braces, parentheses, surrounding whitespace) is refused; a URL with surrounding whitespace is refused too, since values are never trimmed. How a host normalises a URL beyond that (the case of a host name, a default port) is left out, or a "Documented limit" marker.
- A form the contract does not name is a case too, with the outcome the contract gives it: `retryAfter.json` has rows for an ISO date, an RFC 850 date and a misspelt IMF-fixdate (case, weekday, day digits), which are no hint, and `config.json` has rows for the refused uuid forms. A host library that parses more than the contract names must be told to parse less.
- `diverges` maps a language (`csharp`, `go`, `node`, `python`, `rust`) to why that SDK does not give the stated outcome, as in `decoding.json`: a reason that starts with "Documented limit" is a limit of the host, and any other reason is a divergence still to fix. The language's replay fails when the case passes, so whoever fixes it removes the marker.

To add a case, add a row to the file; every replay picks it up. A scenario is a case of `scenarios.json`. To add a function, add the file, its `$defs` entry (the tests find the files from the entries) and a replay of it in each registered language.

To register a language, write one replay test file per fixture file in the language's own tests (it loads the file, applies each case and honours its own `diverges` marker), and map each fixture to its file under the language in `REPLAYS` in `tests/test_behavior_cases.py`, with the call its replays make to load a fixture in `LOAD_CALL`. `task protocol:test` then requires every listed file to exist and, comments aside, to make that call for its own fixture. It also fails on a top-level `examples/*.json` that has no `$defs` entry, other than `decoding.json`, `uploadFrames.json` and `behavior.schema.json`, which are not behaviour fixtures.

### Scenarios

A scenario is a named list of steps that feeds inputs to the SDK core's `step` function one at a time and states what comes out. It pins the rules that need the state, such as the order of a reconnect, which input is stale, how a Job ends, the give-up limit and the liveness window. A replay needs only the core: no socket, clock, HTTP or file. Names are the wire names where a command or a message appears, so every SDK feeds its own generated types.

A scenario has a unique `name`, `steps`, and optionally `row` (the first cell of the Supervision table row it exercises, verbatim; a step may name its own), `settings`, `after` and `diverges` (a language, as above; it applies to the whole scenario). `after` names an earlier scenario. A chain of `after` states `settings` at most once, and a scenario that another names in `after` has no `diverges`: every scenario that continues it replays its steps, so each of those carries the marker itself.

- **Run.** Start from the initial state of a Pipeline with no socket, with the `settings` (integer ms; each absent one keeps the default: `initialMs` 1000, `capMs` 60000, `healthyMs` 30000, `giveUpMs` 900000, `refreshMs` 60000, `silentMs` 60000). With `after`, first run the steps of the named earlier scenario (and its own `after`, recursively) from the initial state, then continue with this scenario's steps from the state they left. `settings` apply to that whole run. Every step of the earlier scenario must hold under them too.
- **Time.** `atMs` is the time of the step in ms since the start of the run, for the monotonic clock and for the wall clock alike; a step that has none keeps the previous step's. It is continuous across an `after` chain (the first step of a scenario is on the same clock as the last step of the one it continues) and never decreases. `wallJumpMs` moves the wall clock that far ahead of the monotonic one from this step on and is cumulative. The start is any wall instant; only differences matter. `random` is a multiple of 1/8 in [0, 1], default 0.5, so that every language computes the same backoff delay exactly.
- **Ids.** The core numbers commands and Jobs "1", "2", ... in the order they are issued. A scenario names them as they come out. The counter also numbers the `setPop` of a reconnect and the `quit`; the liveness ping is the exception, with the reserved id `liveness`. Once a scenario has opened an upload source (a `setSource` with `upload`), nothing later in the run issues an id (no command, no Job, no `setPop` of a reconnect, no `quit`): an SDK may use its counter for other things, and the C# core uses it to tell the reads of an upload apart, so ids after an upload source differ between SDKs.
- **Epoch.** An `in` of kind `message`, `failed`, `exchanged`, `opened` or `reading` carries the epoch of the socket or connect attempt it comes from. The replay stamps the epoch of the latest `connect` output (0 before any), or the `epoch` the step writes: that is how a scenario sends an input from an earlier socket.
- **Timers.** A timer is named by what it is for: `backoff`, `liveness`, or `resend:<id>` (a source waiting to be sent again). `elapsed` feeds the delay running out of the latest timer of that name that a `startTimer` output armed. A replay keeps those names, since a core may number its timers as it likes.
- **Matching.** `out` is the whole list of outputs of the step: the lengths must agree. Each item is matched as a subset: only the keys the fixture writes are compared, `kind` is always written, and a key written as `null` must be null or absent in the output. An array inside a matched value is compared element by element and must have the same length. The `send` items must match the `send` outputs one to one in the order written, because the order of the wire is the contract. Every other item is matched as a multiset: each written item takes a distinct output that it matches, whatever the order the core gives them in. First fit in the order written is enough for these lists, as long as an item is written specific enough that it cannot take the output of another (name the `job` or `command`). `state`, when written, is matched the same way against the projection below; an array in it (`timers`, `sources`) is compared element by element in order.

`in`:

| `kind` | Other keys | The input |
|---|---|---|
| `setPop` | `pop` (the pop JSON) | the caller sets a pop |
| `setSource` | `live`?, `upload`? (`contentType`, `length`?) | the caller opens a source: a URL source, or with `upload` one of that `contentType` whose content is a stream that can be opened again, of that known length (a known length up to 8 MiB is read whole and sent combined, anything else is chunked); the `setSource` the core sends carries the `contentType` as `upload.contentType` |
| `stopSource` | `id` | the caller cancels the Job |
| `ping`, `quit` | | the caller pings, or closes the Pipeline |
| `message` | `message` (the server's JSON), `epoch`? | the decoded server message |
| `failed` | `failure` (as in `classify.json`), `epoch`? | what the shell observed go wrong |
| `exchanged` | `expiresInMs`, `epoch`? | the key was exchanged for a token that expires that long after the step |
| `opened`, `reading` | `epoch`? | the socket opened; the shell starts to wait for a frame |
| `elapsed` | `timer` | the delay of that timer ran out |
| `uploadFailed` | `id` | the caller's stream failed, for the latest read the core asked for of that source |

`out`, in the order the core gives them; the keys after `kind` are the ones a fixture may write:

| `kind` | Keys | Meaning |
|---|---|---|
| `issued` | `id` | the id the core gave the command or Job the input made |
| `send` | `command` (the command JSON) or `binary` (`chunk`, `combined`) | a frame to send |
| `readUpload` | `id`, `whole` | read the bytes of an upload (the whole content, or a chunk) |
| `deliver` | `job`, `message` (the JSON of the message the Job receives: `end`, `dropped`, ..., `reconnecting` or `reconnected` as in `schema/reconnectingMessage.json`) | a message for a Job |
| `closeJob` | `job`, `error`, `fromCaller` (all three always written) | the Job has nothing more to deliver and this is its outcome. `error` is a cause, or null for a normal end. `fromCaller` is true when the Job ends with the failure of the caller's own stream: that failure is not an SDK error, so `error` is null then. A normal end is `error` null with `fromCaller` false, which is how a replay tells a caller's stream failure from a normal end and from a cancel |
| `completed` | `command` | the command's answer arrived |
| `commandFailed` | `command`, `error` (a cause) | the command failed |
| `connect` | `epoch`, `exchange` | open a socket now, exchanging the key first or not |
| `accept` | `epoch` | keep the socket that opened |
| `goIdle` | `socketFailed` | let go of the socket and stay without one |
| `closeSocket` | | close the socket, the Pipeline goes on |
| `startTimer` | `timer`, `delayMs` | |
| `cancelTimer` | `timer` | |

A cause is `kind`, and `status`, `closeCode` and `error` where they apply, as in `classify.json`.

`state` is a projection of what the core holds: `phase` (`idle`, `connecting`, `backingOff`, `open`, `closed`), `epoch`, `reconnects` (every attempt that followed a failure, failed ones included), `timers` (the names of the armed timers, in the order they were armed) and `sources` (the open sources in order, each with its `id` and the flags `cancelled`, `stopping` (cancelled, or its stream failed) and `awaitingResend`). The expectation is a subset of the projection: a flag the fixture does not write is not checked, so a fixture writes a flag as `false` where it matters.

What a scenario does not pin: message text, the identity of an error object, the bytes of a binary frame, the pop the core holds (it shows in what a reconnect sends), the counters of malformed frames and the last error `status()` reports, and the bytes an upload read returns.

## Generated types

`task protocol:generate` writes the types into each Language SDK from these schemas, and `task protocol:generate:check` fails when a generated file is stale. Run the first after any schema change and commit the result. Never edit a generated file. The C# emitter also writes the tags of each open union as `KnownTags`, so `decode` can tell an unknown tag from a known one that failed to parse; no other emitter needs it yet. It writes `PublicTypes.Names` too, the names of the types it made public, which a C# test compares with the assembly's exported types. A keyword or shape the generator cannot express, or two generated types with one name, fails generation with the file, the path and the keyword. So does a union whose variants the decoders cannot tell apart. A tagged variant must require its `type` const, and no two may share one. At most one variant may have an open `type`, and it must exclude every sibling's tag (`not: {"const": ...}` on a string, or an `enum` without it). Any other variant is picked by the first key, by name, that it requires and no other variant has as a property, and then every variant in the union must set `additionalProperties: false`. A value holding the selector keys of two keyed variants decodes as `Unknown`. A variant listed twice fails too. Decoders try tagged and keyed variants in schema order, and the open-`type` variant last. This assumes the schemas pass the meta-schema check in `task protocol:validate`. A property name must be a plain identifier (`[A-Za-z][A-Za-z0-9_]*`), and generation fails when two property names, or two enum values, become one identifier in any language after its casing and keyword rules, or when one becomes a name the generated code already uses (such as `raw`). A keyword gets another identifier only in that language (Python `from_`, Rust `r#for` or `self_`) and keeps its wire key. A `const` property key is exempt from the identifier rule (`x-kind` is fine). Instead, a `const` key, a `const` value and an enum value must not hold a quote (`"` or `'`), a backslash or a character that is not printable, because the generated code writes them into string literals as they are. An inline union variant must give a type name that is an identifier (a tag `get-graph` fails). Other type names are not checked yet. Decoders ignore `additionalProperties: true|false` and a `not: {"const": ...}` on a string (the generator reads them only for the union rules), so they accept more than the schema allows: they keep unknown fields even on a closed object. [ADR 0003](../docs/adr/0003-one-in-repo-generator-writes-the-protocol-types.md) has the rules.

## Binary frames

JSON Schema cannot describe these. Every binary message starts with one kind byte.

| Kind | Layout |
|---|---|
| `0x01` chunk | `[0x01][media bytes]` |
| `0x02` combined | `[0x02][header length: 4 bytes, big endian][header: a setSource command, UTF-8 JSON][media bytes]` |

`examples/uploadFrames.json` is the fixture for every Language SDK's frame codec. The C# SDK replays it today; Go, Rust and Python have no frame builder yet, and the Python test only checks that the fixture is consistent with itself. It is an array of cases: `name`, `kind` (`chunk` or `combined`), `header` (the `setSource` command, combined only), `media` (hex) and `frame` (the whole frame, hex). A chunk frame must equal `frame` byte for byte. A combined frame is checked by splitting it, because key order and spacing in the header belong to each JSON writer: the kind byte, a length equal to the number of header bytes (UTF-8 bytes, not characters), a header that parses to `header`, and the media unchanged. A `frame` holds its header as raw UTF-8, so a header with non-ASCII text is longer in bytes than in characters. That case guards an SDK whose JSON writer emits raw UTF-8: a length counted in characters fails it. The C# writer escapes non-ASCII text (`\u00e9`), which is valid JSON, so characters and bytes agree there and it cannot miscount. The cases include an empty media, such a header and a header longer than 255 bytes, so a length written in one byte or counted in characters fails. `task protocol:test` checks that each `frame` splits into its case's own fields, that a header has more bytes than characters, and that each header is a valid command.

## Out of scope

WHIP and the one-image POST.
