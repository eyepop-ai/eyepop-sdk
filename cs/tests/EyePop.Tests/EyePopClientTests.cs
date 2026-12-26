using Xunit;

namespace EyePop.Tests;

public class EyePopClientTests
{
    private static EyePopClient Client(EyePopOptions? options, params (string Name, string Value)[] environment)
    {
        var variables = environment.ToDictionary(variable => variable.Name, variable => variable.Value);
        return new EyePopClient(options, variables.GetValueOrDefault);
    }

    [Theory]
    [InlineData("jwt", "key", "env-jwt", "env-key", "jwt")]
    [InlineData(null, "key", "env-jwt", "env-key", "key")]
    [InlineData(" ", "", "env-jwt", "env-key", "env-jwt")]
    [InlineData(null, null, " ", "env-key", "env-key")]
    public void The_credential_is_the_first_set_of_jwt_api_key_and_their_variables(
        string? jwt, string? apiKey, string environmentJwt, string environmentApiKey, string expected)
    {
        var options = new EyePopOptions { Jwt = jwt, ApiKey = apiKey };

        var client = Client(options, ("EYEPOP_JWT", environmentJwt), ("EYEPOP_API_KEY", environmentApiKey));

        Assert.Equal(expected, client.Settings.RequireCredential());
    }

    [Fact]
    public void Without_a_credential_the_client_is_made_and_requiring_one_throws_missing_api_key()
    {
        var client = Client(null);

        var failure = Assert.Throws<EyePopException>(client.Settings.RequireCredential);
        Assert.Equal(ErrorCode.MissingApiKey, failure.Code);
    }

    [Fact]
    public void Options_win_over_the_environment()
    {
        var options = new EyePopOptions
        {
            AccountUuid = "account",
            PipelineUrl = "https://pipeline.example.com",
            AuthUrl = "https://auth.example.com",
            Timeout = TimeSpan.FromSeconds(10),
        };

        var client = Client(options,
            ("EYEPOP_ACCOUNT_UUID", "env-account"), ("EYEPOP_URL", "http://localhost:8080"), ("EYEPOP_AUTH_URL", "http://localhost:8081"));

        Assert.Equal(
            new Settings(null, "account", "https://pipeline.example.com", "https://auth.example.com", TimeSpan.FromSeconds(10)),
            client.Settings);
    }

    [Fact]
    public void The_environment_fills_what_the_options_leave_unset()
    {
        var client = Client(new EyePopOptions(),
            ("EYEPOP_ACCOUNT_UUID", "env-account"), ("EYEPOP_URL", "http://localhost:8080"), ("EYEPOP_AUTH_URL", "http://localhost:8081"));

        Assert.Equal(
            new Settings(null, "env-account", "http://localhost:8080", "http://localhost:8081", TimeSpan.FromMinutes(15)),
            client.Settings);
    }

    [Theory]
    [InlineData(null, "https://pipeline.eyepop.ai", "https://compute.eyepop.ai")]
    [InlineData("https://pipeline.staging.eyepop.xyz", "https://pipeline.staging.eyepop.xyz", "https://compute.staging.eyepop.xyz")]
    [InlineData("http://localhost:8080", "http://localhost:8080", "https://compute.eyepop.ai")]
    public void The_auth_url_follows_the_host_of_the_pipeline_url(string? given, string pipelineUrl, string authUrl)
    {
        var client = Client(new EyePopOptions { PipelineUrl = given });

        Assert.Equal((pipelineUrl, authUrl), (client.Settings.PipelineUrl, client.Settings.AuthUrl));
    }

    [Fact]
    public void Version_is_a_plain_version_without_build_metadata()
    {
        var version = EyePopClient.Version;

        Assert.Matches(@"^\d+\.\d+\.\d+", version);
        Assert.DoesNotContain("+", version);
    }
}
