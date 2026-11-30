using System.Text.Json.Nodes;
using EyePop.Core;
using Xunit;

namespace EyePop.Tests;

// Replays protocol/examples/classify.json: the failure table of docs/sdk-interface.md, decided by Supervision.Classify.
public class BehaviorClassifyTests
{
    public static IEnumerable<object[]> Cases() => BehaviorFixtures.Names("classify.json");

    [Theory]
    [MemberData(nameof(Cases))]
    public void A_classify_case_has_its_stated_verdict(string name) => BehaviorFixtures.Replay("classify.json", name, Problem);

    private static string? Problem(JsonNode c)
    {
        bool Fact(string key) => c["facts"]?[key]?.GetValue<bool>() ?? false;

        var got = Supervision.Classify(FailureOf(c["failure"]!), Fact("popPending"), Fact("upgradeRetried"), Fact("hasWork"));

        return Differences(got, c["verdict"]!);
    }

    private static Failure FailureOf(JsonNode failure)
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

    private static string? Differences(Verdict got, JsonNode want)
    {
        var kind = want["kind"]!.GetValue<string>();
        var (gotKind, cause) = got switch
        {
            Verdict.Retry r => ("retry", r.Cause),
            Verdict.Terminal t => ("terminal", t.Cause),
            Verdict.PopStopped p => ("popStopped", p.Cause),
            _ => ("idle", null),
        };
        if (gotKind != kind)
        {
            return $"verdict is {gotKind}, want {kind}";
        }
        if (cause is null)
        {
            return null;
        }
        if (CauseOf(cause) != CauseOf(want["cause"]!))
        {
            return $"cause is {CauseOf(cause)}, want {CauseOf(want["cause"]!)}";
        }
        if (got is not Verdict.Retry retry)
        {
            return null;
        }
        var gotFlags = $"floorMs={(long?)retry.Floor?.TotalMilliseconds} immediate={retry.Immediate} forceExchange={retry.ForceExchange} upgradeRetry={retry.UpgradeRetry}";
        var wantFlags = $"floorMs={want["floorMs"]?.GetValue<long>()} immediate={Flag(want, "immediate")} forceExchange={Flag(want, "forceExchange")} upgradeRetry={Flag(want, "upgradeRetry")}";
        return gotFlags == wantFlags ? null : $"retry is {gotFlags}, want {wantFlags}";
    }

    private static bool Flag(JsonNode node, string key) => node[key]?.GetValue<bool>() ?? false;

    // Kind, status, close code and error only: the message text is not part of the contract.
    private static string CauseOf(EyePopException cause) => $"{cause.Kind.ToWire()} status={cause.Status} closeCode={cause.CloseCode} error={cause.Error}";

    private static string CauseOf(JsonNode cause) =>
        $"{cause["kind"]!.GetValue<string>()} status={cause["status"]?.GetValue<int>()} closeCode={cause["closeCode"]?.GetValue<int>()} error={cause["error"]?.GetValue<string>()}";
}
