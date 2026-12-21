using System.Text.Json.Nodes;
using EyePop.Core;
using Xunit;

namespace EyePop.Tests;

public class BehaviorDispatchTests
{
    public static IEnumerable<object[]> Cases() => BehaviorFixtures.Names("dispatch.json");

    [Theory]
    [MemberData(nameof(Cases))]
    public void A_dispatch_case_calls_its_stated_handlers(string name) => BehaviorFixtures.Replay("dispatch.json", name, Problem);

    private static string? Problem(JsonNode c)
    {
        var registrations = c["handlers"]!.AsArray().Select(h => new Registration(h!["id"]!.GetValue<string>(), h["on"]!.GetValue<string>())).ToList();
        var notices = c["notices"]!.AsArray().Select(n => new Notice((n!["message"] ?? n["event"])!.GetValue<string>(), n["run"]?.GetValue<string>()));
        var want = c["calls"]!.AsArray().Select(Describe).ToList();

        var got = notices.SelectMany(n => Dispatch.Calls(registrations, n)).Select(call => Describe(call.HandlerId, call.RunId)).ToList();

        return got.SequenceEqual(want) ? null : $"called [{string.Join(", ", got)}], want [{string.Join(", ", want)}]";
    }

    private static string Describe(JsonNode? call) => Describe(call!["handler"]!.GetValue<string>(), call["run"]?.GetValue<string>());

    private static string Describe(string handler, string? run) => run is null ? handler : $"{handler} for {run}";
}
