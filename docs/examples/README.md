# EyePop SDK examples

A small app per language that runs real pops against a real EyePop environment and prints what came back. Each scenario is one self-contained block holding its pop and the few SDK calls that run it, meant to be read and copied.

| Language | Directory |
|----------|-----------|
| C# | [cs/](cs/) |

## Run the C# example

You need the [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0) and an EyePop API key from the [dashboard](https://dashboard.eyepop.ai). From the repository root:

```sh
export EYEPOP_API_KEY=...
dotnet run --project docs/examples/cs              # the objects scenario on the bundled sample image
dotnet run --project docs/examples/cs -- all       # every scenario in turn
dotnet run --project docs/examples/cs -- --help    # every command and option
```

## Scenarios

Each runs on `docs/examples/media/sample.jpg`, which shows nine people, unless `--file` or `--url` names another.

| Scenario | Pop | Prints |
|----------|-----|--------|
| `objects` (default) | `eyepop.person:latest` | object count and labels |
| `keypoints` | person, then `eyepop.person.2d-body-points:latest` on each person crop | the objects, and the number of key point sets |
| `caption` | `eyepop.vlm.image:latest` with the prompt in `params.prompt` | the caption |

`EYEPOP_ENV=local` runs against a local pipeline with no key; `EYEPOP_URL` and `EYEPOP_AUTH_URL` point the example at any other deployment.

Exit codes: `0` every scenario passed, `1` a scenario failed, `2` the command line or environment is wrong.
