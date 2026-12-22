using EyePop.Core;

namespace EyePop.Shell;

/// <summary>Everything the Pipeline gets from outside itself.</summary>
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

    // Shared: pooled connections are recycled, so a changed DNS record of the auth service is noticed.
    private static readonly HttpClient SharedHttp = new(new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(5) })
    {
        Timeout = Timeout.InfiniteTimeSpan,
    };

    public static Dependencies For(ResolvedConfig config) => new(
        config.Auth is Auth.Exchange exchange ? new HttpExchange(exchange, config.AccountUuid, TimeProvider.System, SharedHttp) : null,
        new ClientWebSocketFactory(TimeProvider.System),
        TimeProvider.System,
        System.Random.Shared.NextDouble,
        Settings.For(config),
        DefaultUpgradeTimeout,
        DefaultDrainLimit);
}
