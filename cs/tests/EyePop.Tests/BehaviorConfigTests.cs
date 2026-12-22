using System.Text.Json.Nodes;
using Xunit;

namespace EyePop.Tests;

public class BehaviorConfigTests
{
    public static IEnumerable<object[]> Cases() => BehaviorFixtures.Names("config.json");

    [Theory]
    [MemberData(nameof(Cases))]
    public void A_config_case_has_its_stated_outcome(string name) => BehaviorFixtures.Replay("config.json", name, Problem);

    private static string? Problem(JsonNode c)
    {
        var env = c["env"]!.AsObject().ToDictionary(p => p.Key, p => p.Value!.GetValue<string>());
        string? Arg(string key) => c["args"]?[key]?.GetValue<string>();
        var args = new Config(Arg("pipelineUrl"), Arg("authUrl"), Arg("apiKey"), Arg("accountUuid"),
            c["args"]?["giveUpMs"] is { } limit ? TimeSpan.FromMilliseconds(limit.GetValue<long>()) : null);

        ResolvedConfig got;
        try
        {
            got = ResolvedConfig.FromEnvironment(env, args);
        }
        catch (EyePopException refused)
        {
            return c["error"] is not { } error
                ? $"refused with {refused.Kind}, want a config"
                : refused.Kind != ErrorKind.InvalidConfig
                    ? $"refused with {refused.Kind}, want InvalidConfig"
                    : error["messageLacks"]!.AsArray().Select(x => x!.GetValue<string>()).FirstOrDefault(secret => refused.Message.Contains(secret)) is { } echoed
                        ? $"the error message echoes '{echoed}'"
                        : null;
        }

        return c["config"] is not { } want ? "built a config, want invalid_config" : Differences(got, want);
    }

    private static string? Differences(ResolvedConfig got, JsonNode want)
    {
        var auth = want["auth"]!;
        var wantAuth = auth["kind"]!.GetValue<string>() == "anonymous"
            ? "anonymous"
            : $"exchange {auth["authUrl"]!.GetValue<string>()} {auth["apiKey"]!.GetValue<string>()}";
        var gotAuth = got.Auth is EyePop.Auth.Exchange exchange ? $"exchange {Url(exchange.AuthUrl)} {exchange.ApiKey}" : "anonymous";
        var gotUuid = got.AccountUuid?.ToString("N");

        return Url(got.PipelineUrl) != want["pipelineUrl"]!.GetValue<string>() ? $"pipelineUrl is {Url(got.PipelineUrl)}"
            : gotAuth != wantAuth ? $"auth is {gotAuth}, want {wantAuth}"
            : gotUuid != want["accountUuid"]?.GetValue<string>() ? $"accountUuid is {gotUuid}"
            : got.GiveUpAfter != TimeSpan.FromMilliseconds(want["giveUpMs"]!.GetValue<long>()) ? $"the give-up limit is {got.GiveUpAfter}"
            : null;
    }

    // A host may or may not write the "/" of an empty path, so the fixture compares without one trailing "/".
    private static string Url(Uri url) => url.AbsoluteUri.EndsWith('/') ? url.AbsoluteUri[..^1] : url.AbsoluteUri;
}
