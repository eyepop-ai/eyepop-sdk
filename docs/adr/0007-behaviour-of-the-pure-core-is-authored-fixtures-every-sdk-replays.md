# The behaviour of the pure core is authored fixtures every Language SDK replays

The rules of the contract that are pure functions (reading a `Retry-After`, the backoff delay, the config built from an environment, the verdict on a failure) are stated as data in `protocol/examples/`, written by hand. Every Language SDK replays them through its own core, so five SDKs cannot drift apart on a rule that only one of them tests. [`decoding.json`](../../protocol/examples/decoding.json) and `uploadFrames.json` already do this for the wire; this extends it to the rules above the wire.

## Decision

- **Authored, not recorded.** A person writes each case from the contract in [`sdk-interface.md`](../sdk-interface.md). The case is the specification of that row, and an SDK that disagrees has a bug or a documented limit.
- **Core-level.** A case is the input and the output of one pure function, or for a scenario a run of the step function over a list of inputs: no sockets, no clock, no HTTP, no files. The random value is an argument, always a multiple of 1/8 so every language computes the same result exactly. Durations are integer milliseconds.
- **Scenarios for the step function.** `step` is a function of its state, so one case would say too little. `scenarios.json` holds named sequences: each step gives one input, the time it happens, the outputs it must produce (all of them, each matched as a subset; the sends and the items marked ordered in the order written, the rest in any order) and the part of the state that matters. The inputs and outputs are written as the protocol's own commands and messages, so another SDK feeds them through its generated types. A scenario names the row of the Supervision table it exercises, and the check is an equality: every row of the table is named by a `classify` case or a scenario, and every name is a row. A scenario pins each rule once; the tests of an SDK that check what a scenario cannot say stay in that SDK.
- **Small.** One file per function, each an array of cases with a unique `name`. A new rule is a new row, and a new function is a new file and a new `$defs` entry in `protocol/examples/behavior.schema.json`.
- **Replayed everywhere, divergences are marked.** A case that an SDK cannot pass carries a `diverges` marker for that language, as in `decoding.json`: a reason starting with "Documented limit" is a limit of the host, any other reason is a bug still to fix. The replay fails when a marker is no longer needed, so whoever fixes the bug removes it.
- **Registered.** `protocol/tests/test_behavior_cases.py` keeps a registry of the languages that replay, the file that replays each fixture and the call they load a fixture with. A language with a core adds itself there, and the test then requires each fixture to be loaded, outside a comment, by its own file. A top-level `examples/*.json` that is not `decoding.json`, `uploadFrames.json` or the schema must have a `$defs` entry.

## Why this is not the recorded transcripts ADR 0005 rejected

[ADR 0005](0005-integration-tests-run-on-real-staging.md) dropped replaying recorded server transcripts offline. These fixtures share none of what made that costly. They hold no server recording, so they carry no large values, no third-party media and no policy for when to re-record. They are small enough to read in full, and each case states one rule that the document already states in words. They exercise the core only, so they do not stand in for a run against the real pipeline, which stays in the integration tests.

## What is not pinned

- Message text. A case compares kinds, codes and statuses, never the words of an error.
- Anything with IO: the sockets, the timers and the HTTP exchange. The core only asks the shell for a timer or a socket: what the shell does with it is not here. The order of the outputs of one step is pinned where the contract states it; the order of frames on a socket is the shell's.
- What `scenarios.json` leaves out of the `step` function: the token's refresh margin and the exchange it forces after a failed one, the healthy window that ends a series of failures, the counters of malformed frames and the last error, the bytes an upload sends under credit, and what a source does when a `setPop` fails while no pop is held. Each is tested in the SDK's own unit tests until a scenario states it.
- How an SDK reports a result: casing, the type of an error, whether a missing value is null or absent.
- How a host library normalises a URL beyond one trailing `/`. The forms of a `Retry-After` and of an account uuid are pinned: any form the contract does not name is a row with the outcome the contract gives it.
