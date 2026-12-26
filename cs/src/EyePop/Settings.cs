namespace EyePop;

internal sealed record Settings(string? Credential, string? AccountUuid, string PipelineUrl, string AuthUrl, TimeSpan Timeout)
{
    private const string ProductionPipelineUrl = "https://pipeline.eyepop.ai";
    private const string ProductionAuthUrl = "https://compute.eyepop.ai";
    private const string StagingAuthUrl = "https://compute.staging.eyepop.xyz";
    private static readonly TimeSpan DefaultTimeout = TimeSpan.FromMinutes(15);

    public static Settings From(EyePopOptions options, Func<string, string?> readEnvironment)
    {
        var pipelineUrl = FirstSet(options.PipelineUrl, readEnvironment("EYEPOP_URL")) ?? ProductionPipelineUrl;
        var credential = FirstSet(options.Jwt, options.ApiKey, readEnvironment("EYEPOP_JWT"), readEnvironment("EYEPOP_API_KEY"));
        var accountUuid = FirstSet(options.AccountUuid, readEnvironment("EYEPOP_ACCOUNT_UUID"));
        var authUrl = FirstSet(options.AuthUrl, readEnvironment("EYEPOP_AUTH_URL")) ?? AuthUrlMatching(pipelineUrl);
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

    private static string AuthUrlMatching(string pipelineUrl)
    {
        var isStaging = Uri.TryCreate(pipelineUrl, UriKind.Absolute, out var url)
            && url.Host.EndsWith(".eyepop.xyz", StringComparison.OrdinalIgnoreCase);
        return isStaging ? StagingAuthUrl : ProductionAuthUrl;
    }
}
