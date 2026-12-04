using EyePop.Protocol;

namespace EyePop.Core;

/// <summary>What the shell observed go wrong. The shell reports it; <see cref="Supervision.Classify"/> decides what to do.</summary>
internal abstract record Failure
{
    /// <summary>The shell watches the liveness window; no message for that long is this failure.</summary>
    public static readonly Failure Silent = new SilentFailure();

    private Failure() { }

    /// <summary>A null status means the exchange could not connect, was reset or timed out.</summary>
    public sealed record Exchange(int? Status, TimeSpan? RetryAfter = null) : Failure;

    /// <summary>A null status means the upgrade could not connect, was reset or timed out.</summary>
    public sealed record Upgrade(int? Status, TimeSpan? RetryAfter = null) : Failure;

    /// <summary>A null code means the socket dropped with no close frame.</summary>
    public sealed record SocketClosed(int? Code, string? Reason) : Failure;

    /// <summary>The shell caught an exception its adapters promise not to throw: a bug in a transport or a stream. A retry may work.</summary>
    public sealed record Unexpected : Failure;

    public sealed record SilentFailure : Failure;
}

internal abstract record Verdict
{
    private Verdict() { }

    /// <summary>Reconnect after the backoff, or after Floor (a Retry-After) when that is longer.</summary>
    public sealed record Retry(EyePopException Cause, TimeSpan? Floor = null) : Verdict;

    /// <summary>The credential is no good: reconnect at once, for the first failure of a series, with a fresh exchange. AfterUpgradeRefusal: the server refused the upgrade, and only one such retry is allowed.</summary>
    public sealed record RetryWithNewToken(EyePopException Cause, bool AfterUpgradeRefusal) : Verdict;

    /// <summary>A retry would fail the same way: the Runs end with the error and the Pipeline goes idle.</summary>
    public sealed record Terminal(EyePopException Cause) : Verdict;

    public sealed record Idle : Verdict;

    /// <summary>The server stopped the pipeline while a setPop was pending: that pop did not apply.</summary>
    public sealed record PopStopped(EyePopException Cause) : Verdict;
}

/// <summary>What the Pipeline was doing when a failure came, which decides some verdicts: a setPop pending, an upgrade already retried with a new token, a Run or command to serve.</summary>
internal sealed record Circumstances(bool PopPending, bool UpgradeRetried, bool HasWork);

/// <summary>The failure table of docs/sdk-interface.md ("Supervision") as a function. The pipeline API does not mark errors retryable yet, so this is the only source of the decision.</summary>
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
        new(ErrorKind.Closed, "the socket closed", closeCode: closed.Code, error: closed.Reason);
}
