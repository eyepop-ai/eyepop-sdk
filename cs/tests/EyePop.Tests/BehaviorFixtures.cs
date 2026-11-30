using System.Text.Json.Nodes;
using Xunit;

namespace EyePop.Tests;

/// <summary>Loads the behaviour fixtures of protocol/examples and replays one case, honouring its `csharp` marker.</summary>
internal static class BehaviorFixtures
{
    public static JsonArray Load(string file) =>
        JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "protocol-examples", file)))!.AsArray();

    public static IEnumerable<object[]> Names(string file) => Load(file).Select(c => new object[] { c!["name"]!.GetValue<string>() });

    /// <summary>Fails when the case does not hold, and also when it holds but is marked as a C# divergence.</summary>
    public static void Replay(string file, string name, Func<JsonNode, string?> problem)
    {
        var c = Load(file).Single(x => x!["name"]!.GetValue<string>() == name)!;
        var found = problem(c);

        if (c["diverges"]?["csharp"] is { } reason)
        {
            Assert.True(found is not null, $"passes but is marked as a known C# divergence ({reason}); remove the marker");
        }
        else
        {
            Assert.True(found is null, found);
        }
    }
}
