using EyePop.Protocol;

namespace EyePop.Core;

internal abstract record Failure
{
    public static readonly Failure Silent = new SilentFailure();

    private Failure() { }

    public sealed record Exchange(int? Status, TimeSpan? RetryAfter = null) : Failure;

    public sealed record Upgrade(int? Status, TimeSpan? RetryAfter = null) : Failure;

    public sealed record SocketClosed(int? Code, string? Reason) : Failure;

    public sealed record Unexpected : Failure;

    public sealed record SilentFailure : Failure;
}

internal abstract record Verdict
{
    private Verdict() { }

    public sealed record Retry(EyePopException Cause, TimeSpan? Floor = null) : Verdict;

    /// <summary>Reconnect at once (first failure of a series) with a fresh exchange. AfterUpgradeRefusal allows only one such retry.</summary>
    public sealed record RetryWithNewToken(EyePopException Cause, bool AfterUpgradeRefusal) : Verdict;

    public sealed record Terminal(EyePopException Cause) : Verdict;

    public sealed record Idle : Verdict;

    public sealed record PopStopped(EyePopException Cause) : Verdict;
}

internal sealed record Circumstances(bool PopPending, bool UpgradeRetried, bool HasWork);

/// <summary>The pipeline API does not mark errors retryable, so this decides.</summary>
internal static class Supervision
{
    public static Verdict Classify(Failure failure, Circumstances circumstances) => failure switch
    {
        Failure.Exchange { Status: null } => new Verdict.Retry(new(ErrorKind.ConnectionFailed, "the token exchange could not connect")),
        Failure.Exchange { Status: int status, RetryAfter: var after } when Retryable(status) =>
            new Verdict.Retry(new(ErrorKind.ExchangeFailed, "the token exchange failed", status: status), after),
        Failure.Exchange { Status: var status } =>
            new Verdict.Terminal(new(ErrorKind.ExchangeFailed, "the token exchange was refused", status: status)),

        Failure.Upgrade { Status: null } => new Verdict.Retry(new(ErrorKind.ConnectionFailed, "the socket could not connect")),
        Failure.Upgrade { Status: 401 or 403 } refused => circumstances.UpgradeRetried
            ? new Verdict.Terminal(new(ErrorKind.UpgradeRefused, "the socket upgrade was refused", status: refused.Status))
            : new Verdict.RetryWithNewToken(new(ErrorKind.UpgradeRefused, "the socket upgrade was refused", status: refused.Status), AfterUpgradeRefusal: true),
        Failure.Upgrade { Status: int status, RetryAfter: var after } when Retryable(status) =>
            new Verdict.Retry(new(ErrorKind.UpgradeRefused, "the pipeline cannot take a socket now", status: status), after),
        Failure.Upgrade { Status: var status } =>
            new Verdict.Terminal(new(ErrorKind.UpgradeRefused, "the socket upgrade was refused", status: status)),

        Failure.Unexpected => new Verdict.Retry(new(ErrorKind.ConnectionFailed, "the transport failed unexpectedly")),

        Failure.SocketClosed { Code: 1011, Reason: "pipeline_stopped" } closed when circumstances.PopPending => new Verdict.PopStopped(Closed(closed)),
        Failure.SocketClosed { Code: 1008, Reason: "credential_expired" } closed =>
            new Verdict.RetryWithNewToken(Closed(closed), AfterUpgradeRefusal: false),
        // The SDK broke the upload protocol, so sending the upload again would break it again.
        Failure.SocketClosed { Code: 1008, Reason: "unexpected_bytes" or "credit_exceeded" } closed => new Verdict.Terminal(Closed(closed)),
        Failure.SocketClosed { Code: 1009 } closed => new Verdict.Terminal(Closed(closed)),
        Failure.SocketClosed { Code: 1000, Reason: "idle" } when !circumstances.HasWork => new Verdict.Idle(),
        Failure.SocketClosed { Code: null } => new Verdict.Retry(new(ErrorKind.ConnectionFailed, "the socket dropped")),
        Failure.SocketClosed closed => new Verdict.Retry(Closed(closed)),

        Failure.SilentFailure => new Verdict.Retry(new(ErrorKind.ConnectionFailed, "the socket went silent")),

        _ => throw new InvalidOperationException("Failure is a closed hierarchy"),
    };

    private static bool Retryable(int status) => status == 429 || status >= 500;

    private static EyePopException Closed(Failure.SocketClosed closed) =>
        new(ErrorKind.Closed, "the socket closed", closeCode: closed.Code, errorCode: closed.Reason);
}
