using System.Globalization;
using System.Text.Json.Nodes;
using EyePop.Shell;
using Xunit;

namespace EyePop.Tests;

// Replays protocol/examples/retryAfter.json.
public class BehaviorRetryAfterTests
{
    public static IEnumerable<object[]> Cases() => BehaviorFixtures.Names("retryAfter.json");

    [Theory]
    [MemberData(nameof(Cases))]
    public void A_retry_after_case_has_its_stated_delay(string name) => BehaviorFixtures.Replay("retryAfter.json", name, Problem);

    private static string? Problem(JsonNode c)
    {
        var now = DateTimeOffset.Parse(c["now"]!.GetValue<string>(), CultureInfo.InvariantCulture);
        long? want = c["delayMs"]?.GetValue<long>();

        var got = RetryAfter.Parse(c["value"]?.GetValue<string>(), now) is { } delay ? (long)delay.TotalMilliseconds : (long?)null;

        return got == want ? null : $"parsed to {got?.ToString() ?? "no hint"} ms, want {want?.ToString() ?? "no hint"}";
    }

    // The fixture states every other value in milliseconds, which cannot hold a number this large.
    [Fact]
    public void A_number_of_seconds_past_the_range_of_a_duration_does_not_overflow() =>
        Assert.All(new[] { "99999999999999999", "123456789012345678901234567890" }, v => Assert.Equal(TimeSpan.FromSeconds(TimeSpan.MaxValue.TotalSeconds / 2), RetryAfter.Parse(v, DateTimeOffset.UnixEpoch)));
}
