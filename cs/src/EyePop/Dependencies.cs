namespace EyePop;

internal sealed record Dependencies(
    HttpClient HttpClient,
    TimeProvider TimeProvider,
    Random Random,
    Func<string, string?> ReadEnvironment,
    Func<string, Stream> OpenFile)
{
    private static readonly HttpClient SharedHttpClient = new(
        new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(2) })
    {
        Timeout = Timeout.InfiniteTimeSpan,
    };

    public static Dependencies Real(HttpClient? httpClient) => new(
        httpClient ?? SharedHttpClient,
        TimeProvider.System,
        Random.Shared,
        Environment.GetEnvironmentVariable,
        File.OpenRead);
}
