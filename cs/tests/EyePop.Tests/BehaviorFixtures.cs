using System.Text.Json.Nodes;
using EyePop.Core;
using Xunit;

namespace EyePop.Tests;

/// <summary>Loads the behaviour fixtures of protocol/examples and replays one case, honouring its `csharp` marker.</summary>
internal static class BehaviorFixtures
{
    public static string Raw(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "protocol-examples", file));

    public static JsonArray Load(string file) => JsonNode.Parse(Raw(file))!.AsArray();

    /// <summary>A case is named by its `name`; a decoding case read from a file is named by that file.</summary>
    public static string NameOf(JsonNode c) => (c["file"] ?? c["name"])!.GetValue<string>();

    public static IEnumerable<object[]> Names(string file) => Load(file).Select(c => new object[] { NameOf(c!) });

    /// <summary>Fails when the case does not hold, and also when it holds but is marked as a C# divergence.</summary>
    public static void Replay(string file, string name, Func<JsonNode, string?> problem)
    {
        var c = Load(file).Single(x => NameOf(x!) == name)!;
        var found = problem(c);
        var rule = c["rule"] is { } named ? $"wire rule {named}: " : "";

        if (c["diverges"]?["csharp"] is { } reason)
        {
            Assert.True(found is not null, $"{rule}passes but is marked as a known C# divergence ({reason}); remove the marker");
        }
        else
        {
            Assert.True(found is null, rule + found);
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
