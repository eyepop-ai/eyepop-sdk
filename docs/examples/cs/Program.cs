using System.Collections;
using EyePop;
using EyePop.Examples;

Options options;
try
{
    options = Options.Parse(args, Scenarios.All.Select(s => s.Name).ToList());
}
catch (UsageException e)
{
    Console.Error.WriteLine(e.Message);
    return 2;
}

if (options.Command is Command.Help)
{
    Console.WriteLine(Options.Usage);
    return 0;
}

if (options.Command is Command.List)
{
    foreach (var (name, _) in Scenarios.All) Console.WriteLine(name);
    return 0;
}

var environment = Environment.GetEnvironmentVariables().Cast<DictionaryEntry>()
    .ToDictionary(e => (string)e.Key, e => (string)(e.Value ?? ""));
Config config;
switch (ConfigSetup.Load(environment))
{
    case ConfigSetup.Result.Ok ok:
        config = ok.Config;
        break;
    case ConfigSetup.Result.MissingKey:
        Console.Error.WriteLine("Set EYEPOP_API_KEY to your EyePop API key; you can create one in the EyePop dashboard at https://dashboard.eyepop.ai");
        return 2;
    case ConfigSetup.Result.Invalid invalid:
        Console.Error.WriteLine(Failure.Describe(invalid.Error));
        return 2;
    default:
        throw new InvalidOperationException("Result is a closed hierarchy");
}

Source source;
try
{
    source = Example.SourceFor(options);
    if (options.Command is Command.Pop { File: var popFile } && !File.Exists(popFile)) throw new ExampleFailure($"file not found: {popFile}");
}
catch (ExampleFailure e)
{
    Console.Error.WriteLine(e.Message);
    return 2;
}

(string Name, Func<Example, Task> Execute)[] scenarios = options.Command switch
{
    Command.All => Scenarios.All,
    Command.Pop pop => [("pop", example => Scenarios.Custom(example, pop.File))],
    Command.Scenario scenario => Scenarios.All.Where(s => s.Name == scenario.Name).ToArray(),
    _ => throw new InvalidOperationException("Command is a closed hierarchy"),
};

var failed = false;
foreach (var (name, execute) in scenarios)
{
    // A fresh deadline per scenario, so one slow pop does not eat the next one's time.
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(options.TimeoutSeconds));
    Example? example = null;
    try
    {
        example = new Example(config, source, options, timeout.Token);
        await execute(example);
        Console.WriteLine($"PASS {name}");
    }
    catch (Exception e)
    {
        Console.WriteLine($"FAIL {name}: {Failure.Describe(e, options.TimeoutSeconds, example?.Predictions > 0)}");
        failed = true;
    }
}

return failed ? 1 : 0;
