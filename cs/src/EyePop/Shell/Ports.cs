using EyePop.Core;

namespace EyePop.Shell;

/// <summary>The value or <see cref="Failure"/> an adapter observed. Such calls throw only on cancellation; <see cref="ISocket.SendAsync"/> throws <see cref="IOException"/>.</summary>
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

    Task<Outcome<Frame>> ReceiveAsync(CancellationToken ct);
}

internal interface ISocketFactory
{
    Task<Outcome<ISocket>> ConnectAsync(Uri pipelineUrl, string? jwt, CancellationToken ct);
}
