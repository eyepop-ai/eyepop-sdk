namespace EyePop;

/// <summary>A failure at EyePop or on the network.</summary>
public class EyePopException : Exception
{
    /// <summary>For programs: one of <see cref="ErrorCode"/>, or a newer code from EyePop.</summary>
    public string Code { get; }

    internal TimeSpan RetryAfter { get; init; }

    /// <summary>Without a <paramref name="message"/>, the SDK words one for the <paramref name="code"/>.</summary>
    public EyePopException(string code, string? message = null, Exception? innerException = null)
        : base(string.IsNullOrEmpty(message) ? MessageFor(code) : message, innerException) =>
        Code = code;

    private static string MessageFor(string code) => code switch
    {
        ErrorCode.MissingApiKey => "Set EYEPOP_API_KEY, or set ApiKey or Jwt in EyePopOptions.",
        ErrorCode.Unauthorized => "EyePop does not accept the API key or JWT.",
        ErrorCode.ConnectionFailed => "EyePop could not be reached, or the connection was lost.",
        ErrorCode.TimedOut => "EyePop did not answer in time.",
        ErrorCode.UnexpectedAnswer => "The SDK cannot read what EyePop sent.",
        ErrorCode.Stopped => "The source was stopped before it finished.",
        ErrorCode.FileUnreadable => "The file could not be read.",
        _ => $"EyePop answered with {code}.",
    };
}
