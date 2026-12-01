# Contributing

## Toolchain

`devbox.json` pins every toolchain (`dotnet-sdk@8`, node, python, go, rust, `go-task`). Run toolchain commands through it so versions match CI.

```bash
devbox run -- task cs:check        # the C# CI gate: lint, typecheck, test
devbox run -- dotnet <args>        # any one-off dotnet command
devbox shell                       # interactive shell with everything on PATH
```

The first run downloads the packages into the Nix store (a few minutes). Later runs start in seconds. `devbox.lock` pins the exact versions; commit it when `devbox.json` changes.

## C# (`cs/`)

Tasks are defined in `cs/Taskfile.yaml` and run from the repo root as `task cs:<name>`, or inside `cs/` as `task <name>`. Wrap them in `devbox run --`.

| Command | What it does |
|---|---|
| `devbox run -- task cs:build` | Build `cs/EyePop.sln` (Release) |
| `devbox run -- task cs:test` | Run the xUnit tests |
| `devbox run -- task cs:coverage` | Run the tests with coverage; the report is `cs/artifacts/coverage/*/coverage.cobertura.xml` |
| `devbox run -- task cs:lint` | `dotnet format --verify-no-changes`; fix with `devbox run -- dotnet format cs/EyePop.sln` |
| `devbox run -- task cs:typecheck` | Build with warnings as errors |
| `devbox run -- task cs:check` | The CI gate: lint, typecheck, test. |
| `devbox run -- dotnet test cs/EyePop.sln --filter "FullyQualifiedName~Name"` | One test |

- The target framework (`net8.0`) is set once, in `cs/Directory.Build.props`. `cs/global.json` pins SDK 8.0.100 with `rollForward: latestFeature`; CI installs it from that file with `actions/setup-dotnet`, Devbox from `dotnet-sdk@8`. Moving to a new .NET changes `Directory.Build.props`, `global.json` and the `devbox.json` pin together.
- The version is never in a file. `package`, `publish` and `verify` take `TAG=vX.Y.Z`; do not run them locally except `publish:dry-run`.
- `bin/`, `obj/` and `artifacts/` are ignored. After a failed restore, delete `cs/**/bin` and `cs/**/obj` and rerun.
- The C# example in `docs/examples/cs/` has its own gate: `devbox run -- task examples:cs:check` (format, build, unit tests; no network). Run it with `devbox run -- task examples:cs -- <args>`. See [docs/examples/README.md](docs/examples/README.md).
- A Language SDK that gets a core registers its replay of the behaviour fixtures: write one test file per fixture in `protocol/examples/` that loads it from the shared folder and applies its cases (`scenarios.json` drives the core's step function: the Scenarios section of that README says what a replay must do), map each fixture to its file under the language in `REPLAYS` in `protocol/tests/test_behavior_cases.py`, and mark a case the language cannot pass with a `diverges` entry ([`protocol/README.md`](protocol/README.md)). `devbox run -- task protocol:check` then fails until every fixture is replayed in that language; a language not in `REPLAYS` is not checked.
- Unit tests must not call a real environment. Integration tests run against staging through a separate private test repository ([ADR 0005](docs/adr/0005-integration-tests-run-on-real-staging.md)).
