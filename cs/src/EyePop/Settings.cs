namespace EyePop;

internal sealed record Settings(string? Credential, string? AccountUuid, Uri PipelineUrl, Uri AuthUrl, TimeSpan Timeout)
{
    private static readonly Uri ProductionPipelineUrl = new("https://pipeline.eyepop.ai");
    private static readonly Uri ProductionAuthUrl = new("https://compute.eyepop.ai");
    private static readonly Uri StagingAuthUrl = new("https://compute.staging.eyepop.xyz");
    private static readonly TimeSpan DefaultTimeout = TimeSpan.FromMinutes(15);

    public static Settings From(EyePopOptions options, Func<string, string?> readEnvironment)
    {
        var pipelineUrl = WebAddress(options.PipelineUrl, nameof(options.PipelineUrl))
            ?? EnvironmentWebAddress(readEnvironment, "EYEPOP_URL")
            ?? ProductionPipelineUrl;
        var authUrl = WebAddress(options.AuthUrl, nameof(options.AuthUrl))
            ?? EnvironmentWebAddress(readEnvironment, "EYEPOP_AUTH_URL")
            ?? AuthUrlMatching(pipelineUrl);
        var credential = FirstSet(options.Jwt, options.ApiKey, readEnvironment("EYEPOP_JWT"), readEnvironment("EYEPOP_API_KEY"));
        var accountUuid = FirstSet(options.AccountUuid, readEnvironment("EYEPOP_ACCOUNT_UUID"));
        var timeout = options.Timeout ?? DefaultTimeout;
        return new Settings(credential, accountUuid, pipelineUrl, authUrl, timeout);
    }

    public string RequireCredential() => Credential ?? throw new EyePopException(ErrorCode.MissingApiKey);

    private static string? FirstSet(params ReadOnlySpan<string?> values)
    {
        foreach (var value in values)
        {
            if (!string.IsNullOrWhiteSpace(value))
                return value.Trim();
        }
        return null;
    }

    private static Uri? EnvironmentWebAddress(Func<string, string?> readEnvironment, string name)
    {
        var text = FirstSet(readEnvironment(name));
        if (text is null)
            return null;
        return Uri.TryCreate(text, UriKind.Absolute, out var url) ? WebAddress(url, name) : throw NotAWebAddress(name, text);
    }

    private static Uri? WebAddress(Uri? url, string name) => url switch
    {
        null => null,
        { IsAbsoluteUri: true, Scheme: "http" or "https" } => url,
        _ => throw NotAWebAddress(name, url.OriginalString),
    };

    private static EyePopException NotAWebAddress(string name, string value) =>
        new(ErrorCode.InvalidRequest, $"{name} must be an http or https address, not \"{value}\".");

    private static Uri AuthUrlMatching(Uri pipelineUrl) =>
        pipelineUrl.Host.EndsWith(".eyepop.xyz", StringComparison.OrdinalIgnoreCase) ? StagingAuthUrl : ProductionAuthUrl;
}
