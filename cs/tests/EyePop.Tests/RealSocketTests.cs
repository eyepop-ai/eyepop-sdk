using System.Net;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json.Nodes;
using EyePop.Protocol;
using Xunit;

namespace EyePop.Tests;

/// <summary>The real Pipeline over the real client socket against an in-process server on a loopback port.</summary>
public sealed class RealSocketTests : IDisposable
{
    private readonly HttpListener _listener = new();
    private readonly Uri _url;

    public RealSocketTests()
    {
        var probe = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        var port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        _listener.Prefixes.Add($"http://127.0.0.1:{port}/");
        _listener.Start();
        _url = new Uri($"http://127.0.0.1:{port}");
    }

    public void Dispose() => _listener.Close();

    // Accepts one socket, applies the pop, then drops the connection when the first source arrives. Later upgrades are refused.
    private Task ServeOneThenRefuse() => Task.Run(async () =>
    {
        var context = await _listener.GetContextAsync();
        var socket = (await context.AcceptWebSocketAsync("eyepop.v1")).WebSocket;
        var buffer = new byte[64 * 1024];
        while (true)
        {
            var received = await socket.ReceiveAsync(buffer, default);
            var command = JsonNode.Parse(Encoding.UTF8.GetString(buffer, 0, received.Count))!;
            switch (command["type"]!.GetValue<string>())
            {
                case "setPop":
                    await socket.SendAsync(Encoding.UTF8.GetBytes($$"""{"type":"result","id":"{{command["id"]}}"}""".Replace("\"\"", "\"")), WebSocketMessageType.Text, true, default);
                    break;
                case "setSource":
                    socket.Abort();
                    context.Response.Abort();
                    while (true)
                    {
                        var next = await _listener.GetContextAsync();
                        next.Response.StatusCode = 503;
                        next.Response.Close();
                    }
            }
        }
    });

    [Fact]
    public async Task A_read_cancelled_while_the_pipeline_is_down_returns_and_Close_returns()
    {
        var served = ServeOneThenRefuse();
        var config = Config.Create(_url, Auth.Anonymous);
        var pipeline = await Pipeline.ConnectAsync(config, new Pop(Array.Empty<PopComponent>()), new CancellationTokenSource(TimeSpan.FromSeconds(10)).Token);
        using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(3));

        var finished = Task.Run(async () =>
        {
            await using var job = pipeline.SetSource(new Source(new Media.Url("rtsp://example/cam")));
            try
            {
                await foreach (var _ in job.Messages().WithCancellation(cancel.Token)) { }
            }
            catch (OperationCanceledException) { }
            await pipeline.CloseAsync();
        });

        await finished.WaitAsync(TimeSpan.FromSeconds(20));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("30")]
    public async Task Connect_cancelled_while_every_upgrade_is_refused_with_503_returns_promptly(string? retryAfter)
    {
        _ = Task.Run(async () =>
        {
            while (true)
            {
                var context = await _listener.GetContextAsync();
                context.Response.StatusCode = 503;
                if (retryAfter is not null) context.Response.Headers["Retry-After"] = retryAfter;
                context.Response.Close();
            }
        });
        using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(3));

        var connecting = Pipeline.ConnectAsync(Config.Create(_url, Auth.Anonymous), new Pop(Array.Empty<PopComponent>()), cancel.Token);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => connecting.WaitAsync(TimeSpan.FromSeconds(15)));
    }
}
