namespace EyePop;

/// <summary>Settings of an <see cref="EyePopClient"/>. What is unset or blank comes from the environment, then from the defaults.</summary>
public sealed class EyePopOptions
{
    /// <summary>Defaults to <c>EYEPOP_API_KEY</c>. A <see cref="Jwt"/> set here or this key wins over <c>EYEPOP_JWT</c>.</summary>
    public string? ApiKey { get; set; }

    /// <summary>Any EyePop JWT, such as a login's. Used instead of the API key. Defaults to <c>EYEPOP_JWT</c>.</summary>
    public string? Jwt { get; set; }

    /// <summary>The account to use, when the key can use several. Defaults to <c>EYEPOP_ACCOUNT_UUID</c>.</summary>
    public string? AccountUuid { get; set; }

    /// <summary>An http or https address. Defaults to <c>EYEPOP_URL</c>, then to production.</summary>
    public Uri? PipelineUrl { get; set; }

    /// <summary>Defaults to <c>EYEPOP_AUTH_URL</c>, then to the one that matches <see cref="PipelineUrl"/>.</summary>
    public Uri? AuthUrl { get; set; }

    /// <summary>How long the SDK keeps trying a photo or the start of a video before it gives the last error. 15 minutes by default.</summary>
    public TimeSpan? Timeout { get; set; }
}
