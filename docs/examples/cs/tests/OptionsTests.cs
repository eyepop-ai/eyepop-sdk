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

    [Fact]
    public void List_and_all_are_commands()
    {
        Assert.Equal(new Command.List(), Parse("list").Command);
        Assert.Equal(new Command.All(), Parse("all").Command);
    }

    [Fact]
    public void A_scenario_name_is_a_scenario_command() => Assert.Equal(new Command.Scenario("classes"), Parse("classes").Command);

    [Fact]
    public void Flags_can_come_before_or_after_the_command()
    {
        var options = Parse("--json", "classes", "--timeout", "5", "--file", "a.jpg");

        Assert.Equal(new Options(new Command.Scenario("classes"), "a.jpg", null, true, 5), options);
    }

    [Fact]
    public void A_pop_file_is_its_own_command()
    {
        Assert.Equal(new Command.Pop("p.json"), Parse("--pop", "p.json").Command);
    }

    [Theory]
    [InlineData("nope")]
    [InlineData("--nope")]
    [InlineData("objects", "classes")]
    [InlineData("--file")]
    [InlineData("--timeout", "0")]
    [InlineData("--timeout", "soon")]
    [InlineData("--file", "a.jpg", "--url", "http://x")]
    [InlineData("--pop", "p.json", "objects")]
    [InlineData("pop")]
    [InlineData("--file", "--json")]
    [InlineData("--json", "--json")]
    [InlineData("--timeout", "5", "--timeout", "6")]
    public void A_wrong_command_line_is_a_usage_error(params string[] args) =>
        Assert.Throws<UsageException>(() => Parse(args));

    [Theory]
    [InlineData("--help")]
    [InlineData("-h")]
    public void Help_is_a_command(string flag) => Assert.Equal(new Command.Help(), Parse(flag).Command);

    [Fact]
    public void The_usage_text_names_every_option()
    {
        foreach (var flag in new[] { "list", "all", "--file", "--url", "--pop", "--json", "--timeout", "--help" })
            Assert.Contains(flag, Options.Usage);
    }
}
