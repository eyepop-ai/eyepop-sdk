# Contributing

`devbox.json` pins every toolchain, so run commands through it to match CI. Run `devbox run -- task` to list every task. `devbox shell` opens a shell with every toolchain on PATH. The first run downloads the packages into the Nix store, which takes a few minutes. When `devbox.json` changes, commit `devbox.lock` with it.

- Generated protocol types are never edited by hand. After a schema change, run `task protocol:generate` and commit the result.
- `task protocol:generate` formats the Go output with `gofmt`, so the Go toolchain must be on `PATH` (devbox provides it).
- A Language SDK with a core replays every behaviour fixture in `protocol/examples/`. `task protocol:check` fails until it does.
- The version is never in a file. `package`, `publish` and `verify` take `TAG=vX.Y.Z`. Do not run them locally, except `publish:dry-run`.
- Unit tests never call a real environment.

## C#

- The target framework is set once, in `cs/Directory.Build.props`. `cs/global.json` pins the SDK, and CI installs it from that file. Moving to a new .NET changes `Directory.Build.props`, `global.json` and the `devbox.json` pin together.
- After a failed restore, delete `cs/**/bin` and `cs/**/obj`, then rerun.
