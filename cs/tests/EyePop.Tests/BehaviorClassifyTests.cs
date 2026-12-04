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

        var got = Supervision.Classify(BehaviorFixtures.FailureOf(c["failure"]!), new Circumstances(Fact("popPending"), Fact("upgradeRetried"), Fact("hasWork")));

        return Differences(got, c["verdict"]!);
    }

    private static string? Differences(Verdict got, JsonNode want)
    {
        var kind = want["kind"]!.GetValue<string>();
        var (gotKind, cause) = got switch
        {
            Verdict.Retry r => ("retry", r.Cause),
            Verdict.RetryWithNewToken r => ("retry", r.Cause),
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
        if (BehaviorFixtures.CauseOf(cause) != BehaviorFixtures.CauseOf(want["cause"]!))
        {
            return $"cause is {BehaviorFixtures.CauseOf(cause)}, want {BehaviorFixtures.CauseOf(want["cause"]!)}";
        }
        var gotFlags = got switch
        {
            Verdict.Retry retry => $"floorMs={(long?)retry.Floor?.TotalMilliseconds} immediate=False forceExchange=False upgradeRetry=False",
            Verdict.RetryWithNewToken retry => $"floorMs= immediate=True forceExchange=True upgradeRetry={retry.AfterUpgradeRefusal}",
            _ => null,
        };
        if (gotFlags is null)
        {
            return null;
        }
        var wantFlags = $"floorMs={want["floorMs"]?.GetValue<long>()} immediate={Flag(want, "immediate")} forceExchange={Flag(want, "forceExchange")} upgradeRetry={Flag(want, "upgradeRetry")}";
        return gotFlags == wantFlags ? null : $"retry is {gotFlags}, want {wantFlags}";
    }

    private static bool Flag(JsonNode node, string key) => node[key]?.GetValue<bool>() ?? false;
}
