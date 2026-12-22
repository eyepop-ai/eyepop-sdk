using Xunit;

namespace EyePop.Examples.Tests;

public class PopFileTests
{
    [Fact]
    public void Each_component_is_kept_as_it_is_written()
    {
        var pop = PopFile.Parse("""{"components":[{"type":"inference","ability":"a","categoryName":"c"},{"type":"tracking"}]}""");

        Assert.Equal(
            ["""{"type":"inference","ability":"a","categoryName":"c"}""", """{"type":"tracking"}"""],
            pop.Components.Select(c => Assert.IsType<RawComponent>(c).Json.ToJsonString()));
    }

    [Fact]
    public void The_options_of_the_pop_are_read()
    {
        var pop = PopFile.Parse("""{"components":[],"postTransform":"$","defaults":{"fps":"1/1"},"depthMap":{"ability":"eyepop.depth:latest","toWorld":true}}""");

        Assert.Equal(("$", "1/1", new PopDepthMap("eyepop.depth:latest", ToWorld: true)), (pop.PostTransform, pop.Defaults?.Fps, pop.DepthMap));
    }

    [Fact]
    public void A_depth_map_names_its_ability_by_uuid()
    {
        var pop = PopFile.Parse("""{"components":[],"depthMap":{"abilityUuid":"0b9a4a7c5d1e4c3a9f2b6e8d1a2c3b4d"}}""");

        Assert.Equal("0b9a4a7c5d1e4c3a9f2b6e8d1a2c3b4d", pop.DepthMap?.Ability);
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("""{"components":[null]}""")]
    [InlineData("""{"components":["a"]}""")]
    [InlineData("""{"components":[{"ability":"a"}]}""")]
    [InlineData("""{"components":[],"depthMap":{}}""")]
    [InlineData("""{"components":[],"depthMap":{"ability":"eyepop.depth"}}""")]
    [InlineData("""{"components":[],"depthMap":{"ability":"eyepop.depth:latest","abilityUuid":"0b9a4a7c5d1e4c3a9f2b6e8d1a2c3b4d"}}""")]
    [InlineData("""{"components":[],"depthMap":{"ability":"eyepop.depth:latest","world":true}}""")]
    [InlineData("""{"components":[],"postTransform":1}""")]
    [InlineData("""{"components":[],"depthmap":{"ability":"d"}}""")]
    public void A_bad_pop_says_so(string json) => Assert.StartsWith("the pop ", Assert.Throws<ExampleFailure>(() => PopFile.Parse(json)).Message);
}
