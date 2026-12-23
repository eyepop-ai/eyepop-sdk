using System.Text.Json;
using EyePop.Protocol;

namespace EyePop.Examples;

public sealed class ExampleFailure(string message) : Exception(message);

public static class Failure
{
    public static string Describe(Exception error, int timeoutSeconds, bool gotPredictions) => error switch
    {
        ExampleFailure => error.Message,
        // Without the network the SDK retries until the deadline, so "unreachable" shows up as a timeout.
        OperationCanceledException => gotPredictions
            ? $"timed out after {timeoutSeconds} seconds; raise it with --timeout"
            : $"timed out after {timeoutSeconds} seconds; check your network, or raise it with --timeout",
        EyePopException e => Describe(e),
        JsonException => "the pop is not valid JSON",
        _ => error.Message,
    };

    public static string Describe(EyePopException error) => error.Kind switch
    {
        ErrorKind.ExchangeFailed => "EyePop rejected the API key; check EYEPOP_API_KEY",
        ErrorKind.ConnectionFailed => "cannot reach EyePop; check your network connection",
        ErrorKind.UpgradeRefused => "EyePop refused the connection; check your API key and network",
        ErrorKind.CommandRejected => $"EyePop rejected the request: {error.Message}",
        ErrorKind.Closed => "the connection closed before the run finished",
        _ => $"invalid configuration: {error.Message}; you can create an API key in the EyePop dashboard at https://dashboard.eyepop.ai",
    };

    /// <summary>Why the source is being sent again, with the server's text when it sent any.</summary>
    public static string Describe(RetryingMessage retry)
    {
        var why = retry.Reason switch
        {
            RetryingMessageReason.Eos => "the stream ended",
            RetryingMessageReason.Error => "the stream failed",
            _ => "EyePop is busy",
        };
        return retry.Message is { } text ? $"{why}: {text}" : why;
    }

    /// <summary>Why the Pipeline is reconnecting. The kind is the wire name of an <see cref="ErrorKind"/>.</summary>
    public static string Describe(Cause cause) => cause.Kind switch
    {
        "connection_failed" => "cannot reach EyePop; check your network connection",
        "closed" => "the connection closed",
        _ => $"EyePop did not take the connection ({cause.Kind}{(cause.Status is { } status ? $", HTTP {status}" : "")})",
    };
}
