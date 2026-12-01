using System.Text;
using EyePop.Core;

namespace EyePop.Shell;

// The seams of the shell. Each has a second implementation in the tests, so the Pipeline runs with no
// network, no real clock and no real randomness.

/// <summary>The short-lived credential the exchange returns. Its printed form never holds the JWT.</summary>
internal sealed record Token(string Jwt, DateTimeOffset ExpiresAt)
{
    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append($"Jwt = ***, ExpiresAt = {ExpiresAt:O}");
        return true;
    }
}

/// <summary>
/// What an adapter reports for a call that returns a value: the value, or the <see cref="Failure"/> it
/// observed. Such a call does not throw for a failure of the transport; cancellation is the only exception
/// it lets through. <see cref="ISocket.SendAsync"/>, which returns nothing, throws <see cref="IOException"/>.
/// </summary>
internal abstract record Outcome<T>
{
    private Outcome() { }

    public sealed record Ok(T Value) : Outcome<T>;

    public sealed record Failed(Failure Failure) : Outcome<T>;
}

internal interface IExchange
{
    Task<Outcome<Token>> ExchangeAsync(CancellationToken ct);
}

internal interface ISocket : IAsyncDisposable
{
    /// <exception cref="IOException">The frame could not be sent. Cancellation is the only other exception.</exception>
    Task SendAsync(Frame frame, CancellationToken ct);

    /// <summary>A dropped socket is a <see cref="Failure.SocketClosed"/> with no code.</summary>
    Task<Outcome<Frame>> ReceiveAsync(CancellationToken ct);
}

internal interface ISocketFactory
{
    Task<Outcome<ISocket>> ConnectAsync(Uri pipelineUrl, string? jwt, CancellationToken ct);
}

/// <summary>
/// Everything the Pipeline gets from outside itself. UpgradeTimeout is how long opening a socket may take (the
/// adapter's own limit, reported as a failed upgrade), and DrainLimit how long a closing socket may take to send
/// what is queued (quit).
/// </summary>
internal sealed record Dependencies(
    IExchange? Exchange,
    ISocketFactory Sockets,
    TimeProvider Time,
    Func<double> Random,
    Settings Settings,
    TimeSpan UpgradeTimeout,
    TimeSpan DrainLimit)
{
    // One client for the process, as HttpClient is meant to be used. Pooled connections are recycled, so a
    // long-running process notices a changed DNS record of the auth service.
    private static readonly HttpClient SharedHttp = new(new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(5) })
    {
        Timeout = Timeout.InfiniteTimeSpan,
    };

    public static Dependencies For(Config config) => new(
        config.Auth is Auth.Exchange exchange ? new HttpExchange(exchange, config.AccountUuid, TimeProvider.System, SharedHttp) : null,
        new ClientWebSocketFactory(TimeProvider.System),
        TimeProvider.System,
        System.Random.Shared.NextDouble,
        new Settings(),
        TimeSpan.FromSeconds(30),
        TimeSpan.FromSeconds(5));
}
