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
}
