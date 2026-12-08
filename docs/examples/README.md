# EyePop SDK examples

## Run the C# example

You need the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) and an EyePop API key from the [dashboard](https://dashboard.eyepop.ai). From the repository root:

```sh
export EYEPOP_API_KEY=<your key>
dotnet run --project docs/examples/cs              # the objects scenario on the bundled sample image
dotnet run --project docs/examples/cs -- all       # every scenario in turn
dotnet run --project docs/examples/cs -- --help    # every command and option
```

Exit codes: `0` every scenario passed, `1` a scenario failed, `2` the command line or environment is wrong.

For the types and how to use them, see the [C# guide](../../cs/README.md).
