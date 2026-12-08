using Xunit;
using static EyePop.Tests.Refusal;

namespace EyePop.Tests;

public class ConfigTests
{
    private static readonly Uri Auth = new("https://compute.example.com");
    private static readonly Uri Pipeline = new("https://pipeline.example.com");

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Exchange_without_an_api_key_is_refused(string key) =>
        Assert.Equal(ErrorKind.InvalidConfig, KindOf(() => new EyePop.Auth.Exchange(Auth, key)));

    [Fact]
    public void Exchange_over_plain_http_to_a_remote_host_is_refused() =>
        Assert.Equal(ErrorKind.InvalidConfig, KindOf(() => new EyePop.Auth.Exchange(new Uri("http://compute.example.com"), "k")));

    [Fact]
    public void A_pipeline_url_over_plain_http_to_a_remote_host_is_refused() =>
        Assert.Equal(ErrorKind.InvalidConfig, KindOf(() => Config.Create(new Uri("http://pipeline.example.com"), EyePop.Auth.Anonymous)));

    [Theory]
    [InlineData("http://localhost:9002")]
    [InlineData("http://127.0.0.1:9002")]
    [InlineData("http://127.4.5.6")]
    [InlineData("http://[::1]:9002")]
    public void Plain_http_to_a_loopback_host_is_accepted(string url) =>
        Assert.Equal(new Uri(url), Config.Create(new Uri(url), EyePop.Auth.Anonymous).PipelineUrl);

    [Fact]
    public void A_url_that_is_not_http_or_https_is_refused() =>
        Assert.Equal(ErrorKind.InvalidConfig, KindOf(() => Config.Create(new Uri("ftp://pipeline.example.com"), EyePop.Auth.Anonymous)));

    [Fact]
    public void The_api_key_is_not_printed()
    {
        var config = Config.Create(Pipeline, new EyePop.Auth.Exchange(Auth, "secret-key"));

        Assert.DoesNotContain("secret-key", config.ToString());
    }

    [Fact]
    public void The_exchange_does_not_print_the_api_key()
    {
        var exchange = new EyePop.Auth.Exchange(Auth, "secret-key");

        Assert.DoesNotContain("secret-key", exchange.ToString());
        Assert.DoesNotContain("secret-key", Config.Create(Pipeline, exchange).Auth.ToString());
    }

    private static Config FromEnv(Dictionary<string, string> env, ConfigArgs? args = null) =>
        Config.FromEnvironment(env, args);

    private static Dictionary<string, string> Env(params (string, string)[] pairs) =>
        pairs.ToDictionary(p => p.Item1, p => p.Item2);

    [Fact]
    public void A_url_with_user_info_is_refused() =>
        Assert.Equal(ErrorKind.InvalidConfig, KindOf(() => Config.Create(new Uri("https://user:pass@pipeline.example.com"), EyePop.Auth.Anonymous)));

    [Fact]
    public void A_missing_pipeline_url_is_invalid_config_not_a_null_reference() =>
        Assert.Equal(ErrorKind.InvalidConfig, KindOf(() => Config.Create(null!, EyePop.Auth.Anonymous)));

    [Fact]
    public void A_missing_auth_is_invalid_config_not_a_null_reference() =>
        Assert.Equal(ErrorKind.InvalidConfig, KindOf(() => Config.Create(Pipeline, null!)));

    [Fact]
    public void A_missing_auth_url_is_invalid_config_not_a_null_reference() =>
        Assert.Equal(ErrorKind.InvalidConfig, KindOf(() => new EyePop.Auth.Exchange(null!, "k")));

    [Fact]
    public void A_url_without_a_key_says_to_set_the_key()
    {
        var error = Assert.Throws<EyePopException>(() => FromEnv(Env(("EYEPOP_URL", "http://localhost:9002"))));

        Assert.Contains("EYEPOP_API_KEY", error.Message);
    }

    [Fact]
    public void The_process_environment_is_read_when_no_map_is_given()
    {
        var name = "EYEPOP_URL";
        var before = Environment.GetEnvironmentVariable(name);
        Environment.SetEnvironmentVariable(name, "http://127.0.0.1:9");
        try
        {
            var config = Config.FromEnvironment(new ConfigArgs(ApiKey: "k"));

            Assert.Equal(new Uri("http://127.0.0.1:9"), config.PipelineUrl);
        }
        finally
        {
            Environment.SetEnvironmentVariable(name, before);
        }
    }
}
