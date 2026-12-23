using EyePop.Core;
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

    [Theory]
    [InlineData("http://localhost:9002")]
    [InlineData("http://127.0.0.1:9002")]
    [InlineData("http://127.4.5.6")]
    [InlineData("http://[::1]:9002")]
    public void Plain_http_to_a_loopback_host_is_accepted(string url) =>
        Assert.Equal(new Uri(url), ResolvedConfig.Create(new Uri(url), EyePop.Auth.Anonymous).PipelineUrl);

    [Fact]
    public void A_url_that_is_not_http_or_https_is_refused() =>
        Assert.Equal(ErrorKind.InvalidConfig, KindOf(() => ResolvedConfig.Create(new Uri("ftp://pipeline.example.com"), EyePop.Auth.Anonymous)));

    [Fact]
    public void The_api_key_is_not_printed()
    {
        var config = ResolvedConfig.Create(Pipeline, new EyePop.Auth.Exchange(Auth, "secret-key"));

        Assert.DoesNotContain("secret-key", config.ToString());
    }

    [Fact]
    public void The_exchange_does_not_print_the_api_key()
    {
        var exchange = new EyePop.Auth.Exchange(Auth, "secret-key");

        Assert.DoesNotContain("secret-key", exchange.ToString());
        Assert.DoesNotContain("secret-key", ResolvedConfig.Create(Pipeline, exchange).Auth.ToString());
    }

    private static Dictionary<string, string> Env(params (string, string)[] pairs) =>
        pairs.ToDictionary(p => p.Item1, p => p.Item2);

    [Fact]
    public void A_url_without_a_key_says_to_set_the_key()
    {
        var error = Assert.Throws<EyePopException>(() => ResolvedConfig.FromEnvironment(Env(("EYEPOP_URL", "http://localhost:9002")), new Config()));

        Assert.Contains("EYEPOP_API_KEY", error.Message);
    }

    [Fact]
    public void Printing_a_Config_does_not_show_the_api_key()
    {
        var printed = new Config(PipelineUrl: "https://pipeline.example.com", ApiKey: "secret-key").ToString();

        Assert.DoesNotContain("secret-key", printed);
        Assert.Contains("https://pipeline.example.com", printed);
    }

    [Fact]
    public void The_give_up_limit_of_a_config_is_both_the_give_up_limit_and_the_wait_bound()
    {
        var settings = Settings.For(ResolvedConfig.Create(Pipeline, EyePop.Auth.Anonymous, giveUpAfter: TimeSpan.FromMinutes(30)));

        Assert.Equal((TimeSpan.FromMinutes(30), TimeSpan.FromMinutes(30)), (settings.GiveUpDuration, settings.WaitBound));
    }

    [Fact]
    public void Printing_a_Config_shows_the_give_up_limit() =>
        Assert.Contains("GiveUpAfter = 00:00:05", new Config(GiveUpAfter: TimeSpan.FromSeconds(5)).ToString());
}
