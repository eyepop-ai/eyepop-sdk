using EyePop.Protocol;

namespace EyePop;

/// <summary>What failed, for <see cref="EyePopException.Kind"/>.</summary>
public enum ErrorKind
{
    /// <summary>The configuration is missing or wrong, or a value such as a <see cref="Source"/>, a <see cref="Pop"/> or an <see cref="Ability"/> is refused as built.</summary>
    InvalidConfig,
    /// <summary>The API key could not be exchanged for a token. <see cref="EyePopException.Status"/> is the HTTP status.</summary>
    ExchangeFailed,
    /// <summary>The pipeline or the auth service could not be reached, or the socket dropped or went silent.</summary>
    ConnectionFailed,
    /// <summary>The pipeline refused the socket upgrade. <see cref="EyePopException.Status"/> is the HTTP status.</summary>
    UpgradeRefused,
    /// <summary>The server refused a command, or the source ended in error. <see cref="EyePopException.ErrorCode"/> holds the server's code, such as <c>queue_full</c> or <c>live_source_open</c>, or <c>end_error</c> when the source ended with end reason error.</summary>
    CommandRejected,
    /// <summary>The Pipeline was closed, or the server closed the socket in a way the SDK does not retry, or kept closing it until the SDK gave up, or the server's pipeline stopped while it applied a pop. <see cref="EyePopException.CloseCode"/> and <see cref="EyePopException.ErrorCode"/> hold the close code and reason when the server closed it.</summary>
    Closed,
}

/// <summary>
/// The SDK's own failure, raised only when a retry would fail the same way or the SDK has stopped retrying.
/// </summary>
public sealed class EyePopException : Exception
{
    /// <summary>What failed.</summary>
    public ErrorKind Kind { get; }

    /// <summary>The HTTP status of the token exchange or the socket upgrade, when the failure came from one.</summary>
    public int? Status { get; }

    /// <summary>The WebSocket close code, when the server closed the socket.</summary>
    public int? CloseCode { get; }

    /// <summary>The server's error code for a refused command, the close reason when the server closed the socket, or <c>end_error</c> when the source ended with end reason error.</summary>
    public string? ErrorCode { get; }

    /// <summary>Creates an <see cref="EyePopException"/>.</summary>
    /// <param name="kind">What failed.</param>
    /// <param name="message">Text for a person. It never holds the API key or a token.</param>
    /// <param name="status">The HTTP status, if any.</param>
    /// <param name="closeCode">The WebSocket close code, if any.</param>
    /// <param name="errorCode">The server's error code or close reason, if any.</param>
    /// <param name="inner">The exception that caused this one, if any.</param>
    public EyePopException(ErrorKind kind, string message, int? status = null, int? closeCode = null, string? errorCode = null, Exception? inner = null)
        : base(message, inner)
    {
        Kind = kind;
        Status = status;
        CloseCode = closeCode;
        ErrorCode = errorCode;
    }
}

internal static class ErrorKindWire
{
    public static Cause ToCause(this EyePopException error) => new(error.Kind.ToWire(), error.Status, error.CloseCode, error.ErrorCode);

    public static string ToWire(this ErrorKind kind) => kind switch
    {
        ErrorKind.InvalidConfig => "invalid_config",
        ErrorKind.ExchangeFailed => "exchange_failed",
        ErrorKind.ConnectionFailed => "connection_failed",
        ErrorKind.UpgradeRefused => "upgrade_refused",
        ErrorKind.CommandRejected => "command_rejected",
        ErrorKind.Closed => "closed",
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };
}
