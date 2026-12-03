using System.Net;
using Xunit;

namespace EyePop.Tests;

/// <summary>An HttpListener on a free loopback port, closed when the test class is disposed. No network beyond loopback.</summary>
[Trait("Category", "Socket")]
public abstract class LoopbackServer : IDisposable
{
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

    public void Dispose() => Listener.Close();
}
