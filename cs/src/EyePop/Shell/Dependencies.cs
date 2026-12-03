using EyePop.Core;

namespace EyePop.Shell;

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
    private static readonly TimeSpan DefaultUpgradeTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan DefaultDrainLimit = TimeSpan.FromSeconds(5);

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
        DefaultUpgradeTimeout,
        DefaultDrainLimit);
}
