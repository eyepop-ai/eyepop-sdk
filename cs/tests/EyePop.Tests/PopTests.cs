using System.Text.Json;
using System.Text.Json.Nodes;
using EyePop.Protocol;
using Xunit;
using static EyePop.Tests.Refusal;

namespace EyePop.Tests;

public class PopTests
{
    private static string Wire(Pop pop) => pop.ToWire().ToJson().ToJsonString();

    private static string Wire(PopComponent component) => component.ToWire().ToJson().ToJsonString();

    private static string ParamsOf(object? value) =>
        new Ability("a:latest", new Dictionary<string, object?> { ["p"] = value }).ToWire().ToJson()["params"]!.ToJsonString();

    private static Dictionary<string, object?> Param(object? value) => new() { ["p"] = value };

    private static JsonObject Json(string text) => JsonNode.Parse(text)!.AsObject();

    [Fact]
    public void An_ability_named_by_its_alias_is_sent_as_ability() =>
        Assert.Equal("""{"ability":"eyepop.person:latest","type":"inference"}""", Wire(new Ability("eyepop.person:latest")));

    [Fact]
    public void An_ability_named_by_its_uuid_is_sent_as_abilityUuid() =>
        Assert.Equal("""{"abilityUuid":"0b9a4a7c-5d1e-4c3a-9f2b-6e8d1a2c3b4d","type":"inference"}""", Wire(new Ability("0b9a4a7c-5d1e-4c3a-9f2b-6e8d1a2c3b4d")));

    [Fact]
    public void An_ability_sends_its_params_and_its_id() =>
        Assert.Equal(
            """{"ability":"a:latest","params":{"confidence":0.5},"id":7,"type":"inference"}""",
            Wire(new Ability("a:latest", new Dictionary<string, object?> { ["confidence"] = 0.5 }, 7)));

    [Fact]
    public void A_variant_of_an_ability_named_by_uuid_keeps_the_uuid() =>
        Assert.Equal(
            """{"abilityUuid":"0b9a4a7c5d1e4c3a9f2b6e8d1a2c3b4d","id":2,"type":"inference"}""",
            Wire(new Ability("0b9a4a7c5d1e4c3a9f2b6e8d1a2c3b4d") with { Id = 2 }));

    [Theory]
    [InlineData(null)]
    [InlineData(" ")]
    [InlineData("eyepop.person")]
    public void A_name_that_is_neither_an_alias_nor_a_uuid_is_refused_where_it_is_given(string? name)
    {
        Assert.Equal(ErrorKind.InvalidConfig, KindOf(() => new Ability(name!)));
        Assert.Equal(ErrorKind.InvalidConfig, KindOf(() => new PopDepthMap(name!)));
    }

    public static TheoryData<object?, string> Accepted() => new()
    {
        { null, """{"p":null}""" },
        { "text", """{"p":"text"}""" },
        { true, """{"p":true}""" },
        { 3, """{"p":3}""" },
        { long.MaxValue, """{"p":9223372036854775807}""" },
        { ulong.MaxValue, """{"p":18446744073709551615}""" },
        { 0.5, """{"p":0.5}""" },
        { 0.1f, """{"p":0.1}""" },
        { 1.10m, """{"p":1.10}""" },
        { new[] { "a", "b" }, """{"p":["a","b"]}""" },
        { new List<object?> { 1, null, new[] { 2.5 } }, """{"p":[1,null,[2.5]]}""" },
        { new Dictionary<string, object?> { ["q"] = 1 }, """{"p":{"q":1}}""" },
        { new Dictionary<string, int> { ["q"] = 1 }, """{"p":{"q":1}}""" },
        { new JsonObject { ["q"] = 1 }, """{"p":{"q":1}}""" },
        { JsonDocument.Parse("""{"q":[1]}""").RootElement, """{"p":{"q":[1]}}""" },
    };

    [Theory]
    [MemberData(nameof(Accepted))]
    public void A_param_value_with_a_json_form_is_sent_in_it(object? value, string expected) => Assert.Equal(expected, ParamsOf(value));

    public static TheoryData<object> RefusedValues() => new()
    {
        DateTime.UnixEpoch, Guid.Empty, DayOfWeek.Monday, 'c', new { Q = 1 }, double.NaN, float.PositiveInfinity, new Dictionary<int, int> { [1] = 1 },
        new List<object> { DateTime.UnixEpoch }, default(JsonElement), JsonValue.Create(double.NaN),
    };

    [Theory]
    [MemberData(nameof(RefusedValues))]
    public void A_param_value_without_one_is_refused_where_the_ability_is_made(object value) =>
        Assert.Equal(ErrorKind.InvalidConfig, KindOf(() => new Ability("a:latest", Param(value))));

    [Fact]
    public void A_refused_param_is_named_by_its_path_and_its_value_is_not_shown()
    {
        var secret = new Uri("https://secret.example.com");
        var value = new Dictionary<string, object?> { ["q"] = new object[] { 1, secret } };

        var error = Assert.Throws<EyePopException>(() => new Ability("a:latest", Param(value)));

        Assert.Contains("p.q[1]", error.Message);
        Assert.DoesNotContain("secret", error.Message);
    }

    [Fact]
    public void Bytes_as_a_param_value_are_refused_with_the_advice_to_send_base64()
    {
        var error = Assert.Throws<EyePopException>(() => new Ability("a:latest", Param(new byte[] { 1, 2 })));

        Assert.Equal(ErrorKind.InvalidConfig, error.Kind);
        Assert.Contains("base64 string", error.Message);
    }

    [Fact]
    public void A_param_value_that_holds_itself_is_refused()
    {
        var loop = new List<object?>();
        loop.Add(loop);

        Assert.Equal(ErrorKind.InvalidConfig, KindOf(() => new Ability("a:latest", Param(loop))));
    }

    [Fact]
    public void Params_set_on_a_variant_are_checked_too() =>
        Assert.Equal(ErrorKind.InvalidConfig, KindOf(() => _ = new Ability("a:latest") with { Params = Param(Guid.Empty) }));

    [Theory]
    [InlineData("""{"type":"tracking","maxAge":3}""")]
    [InlineData("""{"type":"inference","ability":"a","categoryName":"c","forward":{"targets":[{"type":"inference","ability":"b"}]}}""")]
    [InlineData("""{"id":1,"type":"contour","x":1.50}""")]
    public void A_raw_component_is_sent_unchanged(string json) => Assert.Equal(json, Wire(new RawComponent(Json(json))));

    [Fact]
    public void A_legacy_ability_whose_id_is_not_a_uuid_is_reached_with_a_raw_component() =>
        Assert.Equal(
            """{"components":[{"type":"inference","abilityUuid":"yolov7.eyepop.ai"}]}""",
            Wire(new Pop(new RawComponent(Json("""{"type":"inference","abilityUuid":"yolov7.eyepop.ai"}""")))));

    [Fact]
    public void A_raw_component_changed_after_the_pop_was_taken_does_not_change_the_pop()
    {
        var json = Json("""{"type":"tracking"}""");
        var taken = new Pop(new RawComponent(json)).ToWire();

        json["late"] = true;

        Assert.DoesNotContain("late", taken.ToJson().ToJsonString());
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"type":1}""")]
    [InlineData("""{"type":""}""")]
    [InlineData("""{"type":"a","type":"b"}""")]
    public void A_raw_component_without_one_kind_is_refused(string json) =>
        Assert.Equal(ErrorKind.InvalidConfig, KindOf(() => new RawComponent(Json(json))));

    [Fact]
    public void A_null_raw_component_is_refused() => Assert.Equal(ErrorKind.InvalidConfig, KindOf(() => new RawComponent(null!)));

    [Fact]
    public void A_pop_sends_its_components_in_order_and_no_option_it_was_not_given() =>
        Assert.Equal(
            """{"components":[{"ability":"a:latest","type":"inference"},{"type":"tracking"}]}""",
            Wire(new Pop(new Ability("a:latest"), new RawComponent(Json("""{"type":"tracking"}""")))));

    [Fact]
    public void A_pop_sends_its_options()
    {
        var pop = new Pop { PostTransform = "$", Defaults = new SourceDefaults(Fps: "1/1"), DepthMap = new PopDepthMap("eyepop.depth:latest", ToWorld: true) };

        Assert.Equal("""{"components":[],"postTransform":"$","defaults":{"fps":"1/1"},"depthMap":{"ability":"eyepop.depth:latest","toWorld":true}}""", Wire(pop));
    }

    [Fact]
    public void A_depth_map_whose_ability_is_named_by_uuid_is_sent_as_abilityUuid()
    {
        var pop = new Pop { DepthMap = new PopDepthMap("0b9a4a7c5d1e4c3a9f2b6e8d1a2c3b4d") };

        Assert.Equal("""{"components":[],"depthMap":{"abilityUuid":"0b9a4a7c5d1e4c3a9f2b6e8d1a2c3b4d"}}""", Wire(pop));
    }

    [Fact]
    public void A_pop_with_a_null_component_is_refused()
    {
        Assert.Equal(ErrorKind.InvalidConfig, KindOf(() => new Pop(new Ability("a:latest"), null!)));
        Assert.Equal(ErrorKind.InvalidConfig, KindOf(() => new Pop(null!)));
    }

    [Fact]
    public async Task Connect_sends_the_pop_it_was_given()
    {
        var rig = new Rig();
        var connecting = Pipeline.ConnectAsync(new Pop(new Ability("eyepop.person:latest")), Rig.LocalConfig, rig.Deps());
        var socket = await rig.Sockets.Socket(0);

        var setPop = await socket.SentOfType("setPop");

        Assert.Equal("""{"components":[{"ability":"eyepop.person:latest","type":"inference"}]}""", setPop["pop"]!.ToJsonString());
        socket.Say(new { type = "result", id = Rig.Id(setPop) });
        await (await connecting).CloseAsync();
    }
}
