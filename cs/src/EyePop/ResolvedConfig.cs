using System.Text;
using EyePop.Core;

namespace EyePop;

/// <summary>A named pair of pipeline and auth URLs. A null auth URL means no exchange: the pipeline takes anonymous sockets.</summary>
internal sealed record EyePopEnvironment(string Name, Uri PipelineUrl, Uri? AuthUrl)
{
    public static readonly EyePopEnvironment Production = new("production", new("https://pipeline.eyepop.ai"), new("https://compute.eyepop.ai"));
    public static readonly EyePopEnvironment Local = new("local", new("http://127.0.0.1:9002"), null);

    public static EyePopEnvironment Named(string name) => name switch
    {
        "production" => Production,
        "local" => Local,
        _ => throw Refusal("unknown environment"),
    };

    private static EyePopException Refusal(string message) => new(ErrorKind.InvalidConfig, message);
}

internal abstract record Auth
{
    public static readonly Auth Anonymous = new AnonymousAuth();

    private Auth() { }

    public sealed record AnonymousAuth : Auth;

    public sealed record Exchange : Auth
    {
        public Uri AuthUrl { get; }
        public string ApiKey { get; }

        public Exchange(Uri authUrl, string apiKey)
        {
            if (string.IsNullOrWhiteSpace(apiKey))
            {
                throw new EyePopException(ErrorKind.InvalidConfig, "an exchange needs an API key");
            }
            AuthUrl = Urls.Checked(authUrl);
            ApiKey = apiKey;
        }

        // The default print would write the key into logs.
        protected override bool PrintMembers(StringBuilder builder)
        {
            builder.Append($"AuthUrl = {AuthUrl}, ApiKey = ***");
            return true;
        }
    }
}

/// <summary>What a Pipeline connects with. One that exists is valid: nothing downstream checks it again.</summary>
internal sealed record ResolvedConfig
{
    public Uri PipelineUrl { get; }
    public Auth Auth { get; }
    public Guid? AccountUuid { get; }
    public TimeSpan GiveUpAfter { get; }

    private ResolvedConfig(Uri pipelineUrl, Auth auth, Guid? accountUuid, TimeSpan giveUpAfter)
    {
        GiveUpAfter = giveUpAfter;
        PipelineUrl = pipelineUrl;
        Auth = auth;
        AccountUuid = accountUuid;
    }

    public static ResolvedConfig Create(Uri pipelineUrl, Auth auth, Guid? accountUuid = null, TimeSpan? giveUpAfter = null) =>
        new(
            Urls.Checked(pipelineUrl),
            auth ?? throw new EyePopException(ErrorKind.InvalidConfig, "a config needs an auth"),
            accountUuid,
            Positive(giveUpAfter ?? new Settings().GiveUpDuration));

    private static TimeSpan Positive(TimeSpan giveUpAfter) =>
        giveUpAfter > TimeSpan.Zero ? giveUpAfter : throw new EyePopException(ErrorKind.InvalidConfig, "the give-up limit must be more than zero");

    /// <summary>Fills what <paramref name="config"/> leaves unset from <paramref name="environment"/>. A blank value counts as unset; any other value is used as it is.</summary>
    /// <exception cref="EyePopException">Kind <see cref="ErrorKind.InvalidConfig"/>.</exception>
    public static ResolvedConfig FromEnvironment(IReadOnlyDictionary<string, string> environment, Config config)
    {
        string? Get(string name) => environment.TryGetValue(name, out var value) ? NonBlank(value) : null;

        var row = Get("EYEPOP_ENV") is { } name ? EyePopEnvironment.Named(name) : EyePopEnvironment.Production;
        var pipelineUrl = ParseUrl(NonBlank(config.PipelineUrl) ?? Get("EYEPOP_URL")) ?? row.PipelineUrl;
        var authUrl = ParseUrl(NonBlank(config.AuthUrl) ?? Get("EYEPOP_AUTH_URL")) ?? row.AuthUrl;
        var apiKey = NonBlank(config.ApiKey) ?? Get("EYEPOP_API_KEY");

        Auth auth = (authUrl, apiKey) switch
        {
            (null, null) => Auth.Anonymous,
            (null, _) => throw new EyePopException(ErrorKind.InvalidConfig, "an API key needs an auth URL"),
            (_, null) => throw new EyePopException(ErrorKind.InvalidConfig, "an auth URL needs an API key: set EYEPOP_API_KEY"),
            var (url, key) => new Auth.Exchange(url, key),
        };

        return Create(pipelineUrl, auth, ParseGuid(NonBlank(config.AccountUuid) ?? Get("EYEPOP_ACCOUNT_UUID")), config.GiveUpAfter);
    }

    private static string? NonBlank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;

    // TryCreate trims whitespace; the contract does not.
    private static Uri? ParseUrl(string? text) =>
        text is null ? null
        : text.Trim() == text && Uri.TryCreate(text, UriKind.Absolute, out var url) ? url
        : throw new EyePopException(ErrorKind.InvalidConfig, "a URL is not an absolute URL");

    private static Guid? ParseGuid(string? text) =>
        text is null ? null
        // TryParseExact trims whitespace; the contract does not.
        : text.Trim() == text && (Guid.TryParseExact(text, "D", out var id) || Guid.TryParseExact(text, "N", out id)) ? id
        : throw new EyePopException(ErrorKind.InvalidConfig, "the account UUID is not a UUID");
}

internal static class Urls
{
    // Plain http would send the API key or the token in the clear, so only a loopback host may use it.
    // A password in a URL would be printed wherever the URL is.
    public static Uri Checked(Uri url) =>
        url is { IsAbsoluteUri: true, UserInfo: "" } && (url.Scheme == Uri.UriSchemeHttps || (url.Scheme == Uri.UriSchemeHttp && url.IsLoopback))
            ? url
            : throw new EyePopException(ErrorKind.InvalidConfig, "a URL must be https, or http to a loopback host, and hold no user info");
}
