namespace EyePop.Examples;

/// <summary>The command line was wrong. The message says how to fix it.</summary>
public sealed class UsageException(string message) : Exception(message);

/// <summary>What the command line asked the example to do.</summary>
public abstract record Command
{
    private Command() { }

    public sealed record Help : Command;

    /// <summary>Print the scenario names.</summary>
    public sealed record List : Command;

    public sealed record All : Command;

    /// <summary>Run the pop in this JSON file (--pop).</summary>
    public sealed record Pop(string File) : Command;

    public sealed record Scenario(string Name) : Command;
}

/// <summary>What the command line asked for.</summary>
public sealed record Options(Command Command, string? File, string? Url, bool Json, int TimeoutSeconds)
{
    public const int DefaultTimeoutSeconds = 60;
    public const string DefaultCommand = "objects";

    private static readonly (string Name, string Meaning)[] Documented =
    [
        ("list", "Print the scenario names and exit."),
        ("<scenario>", "Run one scenario. With no command, objects runs."),
        ("all", "Run every scenario in turn."),
        ("--file <path>", "Process this file instead of the sample."),
        ("--url <url>", "Process this URL instead of the sample. Not with --file."),
        ("--pop <file.json>", "Run the pop in this JSON file instead of a scenario."),
        ("--json", "Print each prediction as raw JSON instead of the summary line."),
        ("--timeout <seconds>", "Give up on a scenario after this long. Default 60."),
        ("--help, -h", "Print this text and exit."),
    ];

    public static string Usage =>
        "Usage: dotnet run --project docs/examples/cs -- [command] [options]\n\n"
        + string.Join("\n", Documented.Select(d => $"  {d.Name,-20} {d.Meaning}"))
        + "\n\nNeeds EYEPOP_API_KEY in the environment, except with EYEPOP_ENV=local.";

    public static Options Parse(string[] args, IReadOnlyCollection<string> scenarios)
    {
        string? word = null, file = null, url = null, popFile = null;
        var json = false;
        var timeout = DefaultTimeoutSeconds;
        var seen = new HashSet<string>();

        for (var i = 0; i < args.Length; i++)
        {
            string Value() => i + 1 < args.Length && !args[i + 1].StartsWith("--") ? args[++i] : throw new UsageException($"{args[i]} needs a value");

            if (args[i] is "--help" or "-h") return new Options(new Command.Help(), null, null, false, DefaultTimeoutSeconds);
            if (args[i].StartsWith("--") && !seen.Add(args[i])) throw new UsageException($"{args[i]} given twice");

            switch (args[i])
            {
                case "--file": file = Value(); break;
                case "--url": url = Value(); break;
                case "--pop": popFile = Value(); break;
                case "--json": json = true; break;
                case "--timeout":
                    var text = Value();
                    timeout = int.TryParse(text, out var seconds) && seconds > 0
                        ? seconds
                        : throw new UsageException($"--timeout needs a number of seconds above 0, not '{text}'");
                    break;
                case var flag when flag.StartsWith("--"):
                    throw new UsageException($"unknown option {flag}; run with --help for the options");
                case var next when word is null:
                    word = next;
                    break;
                case var next:
                    throw new UsageException($"one command at a time: got '{word}' and '{next}'");
            }
        }

        if (file is not null && url is not null) throw new UsageException("use --file or --url, not both");
        if (popFile is not null && word is not null) throw new UsageException("--pop runs its own pop; drop the scenario name");

        if (word == "pop") throw new UsageException("pop needs --pop <file>");
        var name = word ?? DefaultCommand;
        Command command = popFile is not null
            ? new Command.Pop(popFile)
            : name switch
            {
                "list" => new Command.List(),
                "all" => new Command.All(),
                _ when scenarios.Contains(name) => new Command.Scenario(name),
                _ => throw new UsageException($"unknown scenario '{name}'; run 'list' to see the scenarios"),
            };

        return new Options(command, file, url, json, timeout);
    }
}
