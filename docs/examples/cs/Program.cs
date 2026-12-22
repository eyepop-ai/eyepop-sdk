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
        example = new Example(source, options, timeout.Token);
        await execute(example);
        Console.WriteLine($"PASS {name}");
    }
    catch (EyePopException e) when (e.Kind == ErrorKind.InvalidConfig)
    {
        // The environment is wrong, so every scenario would fail the same way.
        Console.Error.WriteLine(Failure.Describe(e));
        return 2;
    }
    catch (Exception e)
    {
        Console.WriteLine($"FAIL {name}: {Failure.Describe(e, options.TimeoutSeconds, example?.Predictions > 0)}");
        failed = true;
    }
}

return failed ? 1 : 0;
