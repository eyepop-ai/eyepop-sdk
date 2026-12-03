using System.Net;
using System.Net.WebSockets;
using Xunit;

namespace EyePop.Tests;

/// <summary>
/// An HttpListener on a free loopback port. Disposing the test class stops its background loops, closes the
/// listener and rethrows anything a loop failed with. No network beyond loopback.
/// </summary>
[Trait("Category", "Socket")]
public abstract class LoopbackServer : IDisposable
{
    private readonly CancellationTokenSource _stopping = new();
    private readonly List<Task> _background = new();

    protected HttpListener Listener { get; } = new();
    protected Uri ServerUrl { get; }

    protected LoopbackServer()
    {
        // Port 0 is not allowed by HttpListener, so take a free one.
        var probe = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        var port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        Listener.Prefixes.Add($"http://127.0.0.1:{port}/");
        Listener.Start();
        ServerUrl = new Uri($"http://127.0.0.1:{port}");
    }

    /// <summary>Accepts one upgrade to the eyepop.v1 subprotocol and hands the request and the server's socket to the script.</summary>
    protected Task ServeUpgradedAsync(Func<HttpListenerContext, WebSocket, Task> script) =>
        ServeUpgradedAsync<object?>(async (context, socket) => { await script(context, socket); return null; });

    protected Task<T> ServeUpgradedAsync<T>(Func<HttpListenerContext, WebSocket, Task<T>> script) => Task.Run(async () =>
    {
        var context = await Listener.GetContextAsync();
        var upgrade = await context.AcceptWebSocketAsync("eyepop.v1");
        return await script(context, upgrade.WebSocket);
    });

    /// <summary>Runs a server loop until the test class is disposed. Errors other than the loop being stopped surface from Dispose.</summary>
    protected void ServeInBackground(Func<CancellationToken, Task> loop) =>
        _background.Add(Task.Run(() => UntilStopped(loop)));

    private async Task UntilStopped(Func<CancellationToken, Task> loop)
    {
        try
        {
            await loop(_stopping.Token);
        }
        catch (Exception e) when (_stopping.IsCancellationRequested
            && e is OperationCanceledException or HttpListenerException or ObjectDisposedException or WebSocketException)
        {
        }
    }

    public void Dispose()
    {
        _stopping.Cancel();
        Listener.Close();
        if (!Task.WhenAll(_background).Wait(TimeSpan.FromSeconds(5))) throw new TimeoutException("a background server loop did not stop");
        _stopping.Dispose();
    }
}
