# EyePop SDK examples

A small app per language that runs three real pops against a real EyePop environment and prints what came back. Each example is meant to be read and copied: a scenario is one self-contained block holding its pop and the few SDK calls that run it.

| Language | Directory | Status |
|----------|-----------|--------|
| C# | [cs/](cs/) | available |

## Run the C# example

You need the [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0) and an EyePop API key (create one in the dashboard at https://dashboard.eyepop.ai). Devbox is not needed.

```sh
export EYEPOP_API_KEY=...
dotnet run --project docs/examples/cs                 # the objects scenario on the bundled sample image, from any directory
dotnet run --project docs/examples/cs -- list         # the scenario names
dotnet run --project docs/examples/cs -- keypoints --file ./team.jpg
dotnet run --project docs/examples/cs -- all          # every scenario in turn
```

Output of `all` on the sample image, from a live run:

```
prediction objects=9 [person]
PASS objects
prediction objects=9 [person] keypoints=9
PASS keypoints
prediction caption="A group of nine people stands in a row, each holding a white card with a black question mark over their face, creating an anonymous and inquisitive visual."
PASS caption
```

## Scenarios

All three run on the bundled `docs/examples/media/sample.jpg`, which shows nine people.

| Scenario | Pop | Prints |
|----------|-----|--------|
| `objects` (default) | `eyepop.person:latest` | object count and labels |
| `keypoints` | person, then `eyepop.person.2d-body-points:latest` on each person crop | the objects, and the number of key point sets |
| `caption` | `eyepop.vlm.image:latest` with the prompt "Describe the scene in one sentence." | the caption |

The `caption` pop passes the prompt as `params.prompt`, a string; the pipeline ignores a `params.prompts` list for this ability. The caption wording varies from run to run.

Verified live: on 2026-11-25 all three scenarios passed against the staging environment, including from a different working directory. The caption is read from `texts[]`, else from `tokens.text` (the protocol's own example uses it); both print correctly.

## Options

| Option | Meaning |
|--------|---------|
| `list` | Print the scenario names and exit. |
| `<scenario>` | Run one scenario. With no command, objects runs. |
| `all` | Run every scenario in turn. |
| `--file <path>` | Process this file instead of the sample. |
| `--url <url>` | Process this URL instead of the sample. Not with --file. |
| `--pop <file.json>` | Run the pop in this JSON file instead of a scenario. |
| `--json` | Print each prediction as raw JSON instead of the summary line. |
| `--timeout <seconds>` | Give up on a scenario after this long. Default 60. |
| `--help`, `-h` | Print this text and exit. |

`--pop` takes the same `{"components": [...]}` JSON as the scenario blocks. A flag needs a value that does not start with `--`, and a flag given twice is a usage error. `--help` prints the same table.

| Environment variable | Meaning |
|----------------------|---------|
| `EYEPOP_API_KEY` | Required for `production` and `staging`. Leave it unset with `EYEPOP_ENV=local`, which runs without auth. |
| `EYEPOP_ENV` | `production` (default), `staging` or `local`. |
| `EYEPOP_URL`, `EYEPOP_AUTH_URL` | Override the pipeline and auth URLs of the environment. |
| `EYEPOP_ACCOUNT_UUID` | Run as this account, when the key belongs to more than one. |

Exit codes: `0` every scenario passed, `1` a scenario failed, `2` the command line or environment is wrong (a missing `EYEPOP_API_KEY`, an unknown scenario, a bad flag).

## Tests

The argument parsing and the summary lines have unit tests that call no network, and CI runs them. Running a scenario needs a real environment and is not part of CI.
