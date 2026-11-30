using System.Text.Json.Nodes;
using EyePop.Core;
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

    /// <summary>The failure a classify case or a scenario step reports.</summary>
    public static Failure FailureOf(JsonNode failure)
    {
        int? Int(string key) => failure[key]?.GetValue<int>();
        TimeSpan? After() => Int("retryAfterMs") is { } ms ? TimeSpan.FromMilliseconds(ms) : null;

        return failure["kind"]!.GetValue<string>() switch
        {
            "exchange" => new Failure.Exchange(Int("status"), After()),
            "upgrade" => new Failure.Upgrade(Int("status"), After()),
            "closed" => new Failure.SocketClosed(Int("code"), failure["reason"]?.GetValue<string>()),
            "unexpected" => new Failure.Unexpected(),
            "silent" => Failure.Silent,
            var other => throw new InvalidOperationException($"unknown failure kind {other}"),
        };
    }

    // Kind, status, close code and error only: the message text is not part of the contract.
    public static string CauseOf(EyePopException cause) => $"{cause.Kind.ToWire()} status={cause.Status} closeCode={cause.CloseCode} error={cause.Error}";

    public static string CauseOf(JsonNode cause) =>
        $"{cause["kind"]!.GetValue<string>()} status={cause["status"]?.GetValue<int>()} closeCode={cause["closeCode"]?.GetValue<int>()} error={cause["error"]?.GetValue<string>()}";
}
