namespace EyePop;

/// <summary>A failure at EyePop or on the network.</summary>
public class EyePopException : Exception
{
    /// <summary>For programs: one of <see cref="ErrorCode"/>, or a newer code from EyePop.</summary>
    public string Code { get; }

    /// <summary>Without a <paramref name="message"/>, the SDK words one for the <paramref name="code"/>.</summary>
    public EyePopException(string code, string? message = null, Exception? innerException = null)
        : base(string.IsNullOrEmpty(message) ? MessageFor(code) : message, innerException) =>
        Code = code;

    private static string MessageFor(string code) => code switch
    {
        ErrorCode.MissingApiKey => "Set EYEPOP_API_KEY, or set ApiKey or Jwt in EyePopOptions.",
        _ => $"EyePop answered with {code}.",
    };
}
