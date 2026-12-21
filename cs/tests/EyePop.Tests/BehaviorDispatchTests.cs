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
        var notices = c["notices"]!.AsArray().Select(n => new Notice((n!["message"] ?? n["event"])!.GetValue<string>()));
        var want = c["calls"]!.AsArray().Select(id => id!.GetValue<string>()).ToList();

        var got = notices.SelectMany(n => Dispatch.HandlersFor(registrations, n)).Select(r => r.Id).ToList();

        return got.SequenceEqual(want) ? null : $"called [{string.Join(", ", got)}], want [{string.Join(", ", want)}]";
    }
}
