using System.Text.Json;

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
        FormatException => $"the pop is not a valid pop: {error.Message}",
        _ => error.Message,
    };

    public static string Describe(EyePopException error) => error.Kind switch
    {
        ErrorKind.ExchangeFailed => "EyePop rejected the API key; check EYEPOP_API_KEY",
        ErrorKind.ConnectionFailed => "cannot reach EyePop; check your network connection",
        ErrorKind.UpgradeRefused => "EyePop refused the connection; check your API key and network",
        ErrorKind.CommandRejected => $"EyePop rejected the request: {error.Message}",
        ErrorKind.Closed => "the connection closed before the run finished",
        _ => $"invalid configuration: {error.Message}",
    };
}
