using System.Net;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json.Nodes;
using EyePop.Protocol;
using Xunit;

namespace EyePop.Tests;

/// <summary>The real Pipeline over the real client socket against an in-process server on a loopback port.</summary>
public sealed class RealSocketTests : LoopbackServer
{
    // Accepts one socket, applies the pop, then drops the connection when the first source arrives. Later upgrades are refused.
    private async Task ServeOneThenRefuse(CancellationToken stopping)
    {
        var context = await Listener.GetContextAsync();
        var socket = (await context.AcceptWebSocketAsync("eyepop.v1")).WebSocket;
        var buffer = new byte[64 * 1024];
        while (!stopping.IsCancellationRequested)
        {
            var received = await socket.ReceiveAsync(buffer, stopping);
            var command = JsonNode.Parse(Encoding.UTF8.GetString(buffer, 0, received.Count))!;
            switch (command["type"]!.GetValue<string>())
            {
                case "setPop":
                    var result = new JsonObject { ["type"] = "result", ["id"] = command["id"]!.GetValue<string>() };
                    await socket.SendAsync(Encoding.UTF8.GetBytes(result.ToJsonString()), WebSocketMessageType.Text, true, stopping);
                    break;
                case "setSource":
                    socket.Abort();
                    context.Response.Abort();
                    await RefuseUpgrades(retryAfter: null, stopping);
                    return;
            }
        }
    }

    private async Task RefuseUpgrades(string? retryAfter, CancellationToken stopping)
    {
        while (!stopping.IsCancellationRequested)
        {
            var context = await Listener.GetContextAsync();
            context.Response.StatusCode = 503;
            if (retryAfter is not null) context.Response.Headers["Retry-After"] = retryAfter;
            context.Response.Close();
        }
    }

    [Fact]
    public async Task A_read_cancelled_while_the_pipeline_is_down_returns_and_Close_returns()
    {
        ServeInBackground(ServeOneThenRefuse);
        var config = Config.Create(ServerUrl, Auth.Anonymous);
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

        Assert.Equal(PipelineState.Closed, pipeline.Status().State);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("30")]
    public async Task Connect_cancelled_while_every_upgrade_is_refused_with_503_returns_promptly(string? retryAfter)
    {
        ServeInBackground(stopping => RefuseUpgrades(retryAfter, stopping));
        using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(3));

        var connecting = Pipeline.ConnectAsync(Config.Create(ServerUrl, Auth.Anonymous), new Pop(Array.Empty<PopComponent>()), cancel.Token);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => connecting.WaitAsync(TimeSpan.FromSeconds(15)));
    }
}
