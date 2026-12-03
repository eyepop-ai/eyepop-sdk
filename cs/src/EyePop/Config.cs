using System.Text;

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
        _ => throw Refusal("unknown environment: use production or local, or set EYEPOP_URL and EYEPOP_AUTH_URL"),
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

/// <summary>What a Pipeline needs. A Config that exists is valid: nothing downstream checks it again.</summary>
public sealed record Config
{
    /// <summary>The pipeline API root. It is https, or http to a loopback host, and holds no user info.</summary>
    public Uri PipelineUrl { get; }
    internal Auth Auth { get; }
    /// <summary>The account the token is issued for, or null for none. A token without an account runs the socket unbilled.</summary>
    public Guid? AccountUuid { get; }

    private Config(Uri pipelineUrl, Auth auth, Guid? accountUuid)
    {
        PipelineUrl = pipelineUrl;
        Auth = auth;
        AccountUuid = accountUuid;
    }

    internal static Config Create(Uri pipelineUrl, Auth auth, Guid? accountUuid = null) =>
        new(Urls.Checked(pipelineUrl), auth ?? throw new EyePopException(ErrorKind.InvalidConfig, "a config needs an auth"), accountUuid);

    /// <summary>
    /// Builds a Config from a map of environment variables and explicit values. It reads only the map it is given, never the process
    /// environment. Precedence: <paramref name="args"/>, then EYEPOP_URL and EYEPOP_AUTH_URL, then the EYEPOP_ENV row (<c>production</c>
    /// or <c>local</c>), then production. EYEPOP_API_KEY and EYEPOP_ACCOUNT_UUID supply the key and the account. An empty or
    /// whitespace value counts as unset; any other value is used as it is.
    /// </summary>
    /// <param name="environment">The variables to read, such as the process environment copied into a dictionary.</param>
    /// <param name="args">Values that win over <paramref name="environment"/>.</param>
    /// <exception cref="EyePopException">Kind <see cref="ErrorKind.InvalidConfig"/>: a URL or the account UUID cannot be read, a URL is not https (or http to a loopback host) or holds user info, EYEPOP_ENV is unknown, or an auth URL has no API key or the reverse.</exception>
    public static Config FromEnvironment(IReadOnlyDictionary<string, string> environment, ConfigArgs? args = null)
    {
        args ??= new ConfigArgs();
        string? Get(string name) => environment.TryGetValue(name, out var value) ? NonBlank(value) : null;

        var row = Get("EYEPOP_ENV") is { } name ? EyePopEnvironment.Named(name) : EyePopEnvironment.Production;
        var pipelineUrl = ParseUrl(NonBlank(args.PipelineUrl) ?? Get("EYEPOP_URL")) ?? row.PipelineUrl;
        var authUrl = ParseUrl(NonBlank(args.AuthUrl) ?? Get("EYEPOP_AUTH_URL")) ?? row.AuthUrl;
        var apiKey = NonBlank(args.ApiKey) ?? Get("EYEPOP_API_KEY");

        Auth auth = (authUrl, apiKey) switch
        {
            (null, null) => Auth.Anonymous,
            (null, _) => throw new EyePopException(ErrorKind.InvalidConfig, "an API key needs an auth URL"),
            (_, null) => throw new EyePopException(ErrorKind.InvalidConfig, "an auth URL needs an API key: set EYEPOP_API_KEY, or EYEPOP_ENV=local for a pipeline without auth"),
            var (url, key) => new Auth.Exchange(url, key),
        };

        return Create(pipelineUrl, auth, ParseGuid(NonBlank(args.AccountUuid) ?? Get("EYEPOP_ACCOUNT_UUID")));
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

/// <summary>Explicit values for <see cref="Config.FromEnvironment"/>, which win over the environment. They are text; <see cref="Config.FromEnvironment"/> checks them.</summary>
/// <param name="PipelineUrl">The pipeline API root, in place of EYEPOP_URL.</param>
/// <param name="AuthUrl">The URL the API key is exchanged at, in place of EYEPOP_AUTH_URL.</param>
/// <param name="ApiKey">The API key, in place of EYEPOP_API_KEY.</param>
/// <param name="AccountUuid">The account, as hyphenated or 32-digit hex text, in place of EYEPOP_ACCOUNT_UUID.</param>
public sealed record ConfigArgs(string? PipelineUrl = null, string? AuthUrl = null, string? ApiKey = null, string? AccountUuid = null);

internal static class Urls
{
    // Plain http would send the API key or the token in the clear, so only a loopback host may use it.
    // A password in a URL would be printed wherever the URL is.
    public static Uri Checked(Uri url) =>
        url is { IsAbsoluteUri: true, UserInfo: "" } && (url.Scheme == Uri.UriSchemeHttps || (url.Scheme == Uri.UriSchemeHttp && url.IsLoopback))
            ? url
            : throw new EyePopException(ErrorKind.InvalidConfig, "a URL must be https, or http to a loopback host, and hold no user info");
}
