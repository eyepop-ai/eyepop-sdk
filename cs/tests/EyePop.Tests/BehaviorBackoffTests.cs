using System.Text.Json.Nodes;
using EyePop.Core;
using Xunit;

namespace EyePop.Tests;

// Replays protocol/examples/backoff.json.
public class BehaviorBackoffTests
{
    public static IEnumerable<object[]> Cases() => BehaviorFixtures.Names("backoff.json");

    [Theory]
    [MemberData(nameof(Cases))]
    public void A_backoff_case_has_its_stated_delay(string name) => BehaviorFixtures.Replay("backoff.json", name, Problem);

    private static string? Problem(JsonNode c)
    {
        var s = c["settings"];
        var settings = new Settings
        {
            InitialDelay = s?["initialMs"] is { } i ? Ms(i) : new Settings().InitialDelay,
            CapDelay = s?["capMs"] is { } cap ? Ms(cap) : new Settings().CapDelay,
        };
        TimeSpan? floor = c["floorMs"] is { } f ? Ms(f) : null;

        var got = BackoffPolicy.Reconnect(c["attempt"]!.GetValue<int>(), c["random"]!.GetValue<double>(), floor, c["immediate"]?.GetValue<bool>() ?? false, settings);

        var want = Ms(c["delayMs"]!);
        return got == want ? null : $"delayed {got.TotalMilliseconds} ms, want {want.TotalMilliseconds}";
    }

    private static TimeSpan Ms(JsonNode value) => TimeSpan.FromMilliseconds(value.GetValue<long>());
}
