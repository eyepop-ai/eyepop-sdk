using Xunit;

namespace EyePop.Examples.Tests;

public class ConfigSetupTests
{
    private static IReadOnlyDictionary<string, string> Env(params (string, string)[] pairs) =>
        pairs.ToDictionary(p => p.Item1, p => p.Item2);

    [Fact]
    public void A_blank_key_against_an_environment_that_needs_one_is_a_missing_key() =>
        Assert.IsType<ConfigSetup.Result.MissingKey>(ConfigSetup.Load(Env(("EYEPOP_API_KEY", " "))));

    [Fact]
    public void A_blank_key_with_an_unknown_environment_is_invalid_not_a_missing_key()
    {
        var result = ConfigSetup.Load(Env(("EYEPOP_API_KEY", ""), ("EYEPOP_ENV", "no-such-environment")));

        Assert.Equal(ErrorKind.InvalidConfig, Assert.IsType<ConfigSetup.Result.Invalid>(result).Error.Kind);
    }

    [Fact]
    public void A_set_key_with_a_bad_environment_is_invalid() =>
        Assert.IsType<ConfigSetup.Result.Invalid>(ConfigSetup.Load(Env(("EYEPOP_API_KEY", "k"), ("EYEPOP_ENV", "no-such-environment"))));

    [Fact]
    public void The_local_environment_needs_no_key() =>
        Assert.IsType<ConfigSetup.Result.Ok>(ConfigSetup.Load(Env(("EYEPOP_ENV", "local"))));
}
