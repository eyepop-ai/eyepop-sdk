using System.Text.RegularExpressions;

namespace EyePop;

internal static partial class RefusalCodes
{
    public static string Of(int status, string? bodyError) =>
        bodyError is not null && Code().IsMatch(bodyError) ? bodyError : ByStatus(status);

    private static string ByStatus(int status) => status switch
    {
        400 => ErrorCode.AccountRequired,
        401 => ErrorCode.Unauthorized,
        403 => ErrorCode.Forbidden,
        429 => ErrorCode.RateLimited,
        502 or 504 => ErrorCode.ConnectionFailed,
        503 => ErrorCode.Overloaded,
        < 500 => ErrorCode.InvalidRequest,
        _ => ErrorCode.InternalError,
    };

    [GeneratedRegex(@"^[a-z][a-z0-9_]*\z")]
    private static partial Regex Code();
}
