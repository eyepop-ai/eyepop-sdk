using EyePop.Core;

namespace EyePop.Shell;

// The seams of the shell. Each has a second implementation in the tests, so the Pipeline runs with no
// network, no real clock and no real randomness.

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
