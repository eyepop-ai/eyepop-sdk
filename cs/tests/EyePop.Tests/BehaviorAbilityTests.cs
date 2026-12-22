using System.Text.Json.Nodes;
using EyePop.Core;
using Xunit;

namespace EyePop.Tests;

public class BehaviorAbilityTests
{
    public static IEnumerable<object[]> Cases() => BehaviorFixtures.Names("ability.json");

    [Theory]
    [MemberData(nameof(Cases))]
    public void An_ability_case_has_its_stated_outcome(string name) => BehaviorFixtures.Replay("ability.json", name, Problem);

    private static string? Problem(JsonNode c)
    {
        var got = Outcome(c["value"]!.GetValue<string>());
        var want = c["sends"] is { } sends
            ? $"sends ability={sends["ability"]} abilityUuid={sends["abilityUuid"]}"
            : $"refused with {c["error"]!["kind"]}";

        return got == want ? null : $"{got}, want {want}";
    }

    private static string Outcome(string value)
    {
        try
        {
            var (ability, uuid) = AbilityName.ToWire(value);
            return $"sends ability={ability} abilityUuid={uuid}";
        }
        catch (EyePopException refused)
        {
            return $"refused with {refused.Kind.ToWire()}";
        }
    }

    [Fact]
    public void A_refused_name_is_told_to_add_a_tag()
    {
        var error = Assert.Throws<EyePopException>(() => AbilityName.ToWire("eyepop.person"));

        Assert.Contains("add one, such as eyepop.person:latest", error.Message);
    }
}
