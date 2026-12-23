using Xunit;

namespace EyePop.Examples.Tests;

public class OptionsTests
{
    private static readonly string[] Names = ["objects", "classes"];

    private static Options Parse(params string[] args) => Options.Parse(args, Names);

    [Fact]
    public void A_bare_run_is_the_objects_scenario_with_the_defaults()
    {
        var options = Parse();

        Assert.Equal(new Options(new Command.Scenario("objects"), null, null, false, 60), options);
    }
}
