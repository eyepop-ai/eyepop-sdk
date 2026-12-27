using System.Net.WebSockets;

namespace EyePop;

internal sealed record Dependencies(
    HttpClient HttpClient,
    TimeProvider TimeProvider,
    Random Random,
    Func<string, string?> ReadEnvironment,
    Func<string, Stream> OpenFile,
    Func<Uri, IReadOnlyList<string>, CancellationToken, Task<WebSocket>> OpenWebSocket)
{
    private static readonly HttpClient SharedHttpClient = new(
        new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(2) })
    {
        Timeout = Timeout.InfiniteTimeSpan,
    };

    public static Dependencies Real(HttpClient? httpClient)
    {
        var sendingHttpClient = httpClient ?? SharedHttpClient;
        return new(
            sendingHttpClient,
            TimeProvider.System,
            Random.Shared,
            Environment.GetEnvironmentVariable,
            File.OpenRead,
            (url, subprotocols, cancellationToken) =>
                ConnectWebSocketAsync(sendingHttpClient, url, subprotocols, cancellationToken));
    }

    private static async Task<WebSocket> ConnectWebSocketAsync(
        HttpClient httpClient, Uri url, IReadOnlyList<string> subprotocols, CancellationToken cancellationToken)
    {
        var webSocket = new ClientWebSocket();
        foreach (var subprotocol in subprotocols)
            webSocket.Options.AddSubProtocol(subprotocol);
        try
        {
            await webSocket.ConnectAsync(url, httpClient, cancellationToken).ConfigureAwait(false);
            return webSocket;
        }
        catch
        {
            webSocket.Dispose();
            throw;
        }
    }
}
