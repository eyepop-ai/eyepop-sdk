using System.Net;
using System.Net.WebSockets;
using System.Text;
using EyePop.Core;
using EyePop.Shell;
using Xunit;

namespace EyePop.Tests;

/// <summary>The real client socket against an in-process server on a loopback port. No network beyond loopback.</summary>
public sealed class ClientWebSocketFactoryTests : LoopbackServer
{
    [Fact]
    public void The_endpoint_is_the_pipeline_path_over_ws_or_wss()
    {
        Assert.Equal("ws://127.0.0.1:9002/api/v1/pipeline", ClientWebSocketFactory.Endpoint(new Uri("http://127.0.0.1:9002")).ToString());
        Assert.Equal("wss://pipeline.example.com/api/v1/pipeline", ClientWebSocketFactory.Endpoint(new Uri("https://pipeline.example.com/")).ToString());
    }

    [Fact]
    public async Task Connects_with_the_subprotocol_and_the_bearer_token_then_exchanges_text_and_binary_frames_and_the_close_code()
    {
        var served = Task.Run(async () =>
        {
            var context = await Listener.GetContextAsync();
            var auth = context.Request.Headers["Authorization"];
            var upgrade = await context.AcceptWebSocketAsync("eyepop.v1");
            var socket = upgrade.WebSocket;
            var buffer = new byte[1024];
            var received = await socket.ReceiveAsync(buffer, default);
            await socket.SendAsync(Encoding.UTF8.GetBytes($"{auth}|{socket.SubProtocol}|{Encoding.UTF8.GetString(buffer, 0, received.Count)}"), WebSocketMessageType.Text, true, default);
            await socket.SendAsync(new byte[] { 1, 2, 3 }, WebSocketMessageType.Binary, true, default);
            await socket.CloseAsync((WebSocketCloseStatus)1008, "credential_expired", default);
        });

        var socket = Reported.Ok(await new ClientWebSocketFactory(TimeProvider.System).ConnectAsync(ServerUrl, "the-jwt", default));
        await socket.SendAsync(new TextFrame("hello"), default);
        var text = await socket.ReceiveAsync(default);
        var binary = await socket.ReceiveAsync(default);
        var closed = await socket.ReceiveAsync(default);

        Assert.Equal("Bearer the-jwt|eyepop.v1|hello", ((TextFrame)Reported.Ok(text)).Text);
        Assert.Equal(new byte[] { 1, 2, 3 }, ((BinaryFrame)Reported.Ok(binary)).Bytes.ToArray());
        Assert.Equal(new Outcome<Frame>.Failed(new Failure.SocketClosed(1008, "credential_expired")), closed);
        await socket.DisposeAsync();
        await served.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task An_upgrade_the_server_refuses_reports_its_status_and_Retry_After()
    {
        var served = Task.Run(async () =>
        {
            var context = await Listener.GetContextAsync();
            context.Response.StatusCode = 503;
            context.Response.Headers["Retry-After"] = "12";
            context.Response.Close();
        });

        var failure = Reported.Failed<ISocket, Failure.Upgrade>(await new ClientWebSocketFactory(TimeProvider.System).ConnectAsync(ServerUrl, null, default));

        Assert.Equal(503, failure.Status);
        Assert.Equal(TimeSpan.FromSeconds(12), failure.RetryAfter);
        await served;
    }

    [Fact]
    public async Task A_server_that_is_not_there_is_an_upgrade_failure_with_no_status()
    {
        Listener.Close();

        var failure = Reported.Failed<ISocket, Failure.Upgrade>(await new ClientWebSocketFactory(TimeProvider.System).ConnectAsync(ServerUrl, null, default));

        Assert.Null(failure.Status);
    }

    [Fact]
    public async Task A_dropped_connection_with_no_close_frame_is_Closed_with_no_code()
    {
        var served = Task.Run(async () =>
        {
            var context = await Listener.GetContextAsync();
            var upgrade = await context.AcceptWebSocketAsync("eyepop.v1");
            upgrade.WebSocket.Abort();
            context.Response.Abort();
        });

        await using var socket = Reported.Ok(await new ClientWebSocketFactory(TimeProvider.System).ConnectAsync(ServerUrl, null, default));
        var closed = await socket.ReceiveAsync(default).WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(new Outcome<Frame>.Failed(new Failure.SocketClosed(null, null)), closed);
        await served.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task A_message_over_the_cap_closes_the_socket_with_1009_and_is_reported_as_Closed()
    {
        var served = Task.Run(async () =>
        {
            var context = await Listener.GetContextAsync();
            var upgrade = await context.AcceptWebSocketAsync("eyepop.v1");
            await upgrade.WebSocket.SendAsync(new byte[100], WebSocketMessageType.Binary, true, default);
            var buffer = new byte[16];
            var answer = await upgrade.WebSocket.ReceiveAsync(buffer, default);
            return answer.CloseStatus;
        });

        await using var socket = Reported.Ok(await new ClientWebSocketFactory(TimeProvider.System, maxMessageBytes: 99).ConnectAsync(ServerUrl, null, default));
        var closed = await socket.ReceiveAsync(default).WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(new Outcome<Frame>.Failed(new Failure.SocketClosed(1009, "message_too_big")), closed);
        Assert.Equal((WebSocketCloseStatus)1009, await served.WaitAsync(TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public async Task A_message_of_exactly_the_cap_is_delivered()
    {
        var served = Task.Run(async () =>
        {
            var context = await Listener.GetContextAsync();
            var upgrade = await context.AcceptWebSocketAsync("eyepop.v1");
            await upgrade.WebSocket.SendAsync(new byte[100], WebSocketMessageType.Binary, true, default);
            await upgrade.WebSocket.CloseAsync(WebSocketCloseStatus.NormalClosure, null, default);
        });

        var socket = Reported.Ok(await new ClientWebSocketFactory(TimeProvider.System, maxMessageBytes: 100).ConnectAsync(ServerUrl, null, default));
        var message = await socket.ReceiveAsync(default).WaitAsync(TimeSpan.FromSeconds(5));
        var closed = await socket.ReceiveAsync(default).WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(100, ((BinaryFrame)Reported.Ok(message)).Bytes.Length);
        Assert.Equal(1000, Assert.IsType<Failure.SocketClosed>(Assert.IsType<Outcome<Frame>.Failed>(closed).Failure).Code);
        await socket.DisposeAsync();
        await served.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task A_text_frame_and_a_binary_frame_each_reach_the_server_as_one_complete_message_of_their_type()
    {
        var served = Task.Run(async () =>
        {
            var context = await Listener.GetContextAsync();
            var upgrade = await context.AcceptWebSocketAsync("eyepop.v1");
            var buffer = new byte[1024];
            var text = await upgrade.WebSocket.ReceiveAsync(buffer, default);
            var binary = await upgrade.WebSocket.ReceiveAsync(buffer, default);
            return (text.MessageType, text.EndOfMessage, binary.MessageType, binary.EndOfMessage);
        });

        await using var socket = Reported.Ok(await new ClientWebSocketFactory(TimeProvider.System).ConnectAsync(ServerUrl, null, default));
        await socket.SendAsync(new TextFrame("hello"), default);
        await socket.SendAsync(new BinaryFrame(new byte[] { 1, 2, 3 }), default);

        Assert.Equal((WebSocketMessageType.Text, true, WebSocketMessageType.Binary, true), await served.WaitAsync(TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public async Task A_send_on_a_socket_that_was_disposed_fails_with_IOException()
    {
        var served = Task.Run(async () =>
        {
            var context = await Listener.GetContextAsync();
            await context.AcceptWebSocketAsync("eyepop.v1");
        });
        var socket = Reported.Ok(await new ClientWebSocketFactory(TimeProvider.System).ConnectAsync(ServerUrl, null, default));
        await served.WaitAsync(TimeSpan.FromSeconds(5));
        await socket.DisposeAsync();

        await Assert.ThrowsAsync<IOException>(() => socket.SendAsync(new TextFrame("late"), default));
    }

    [Fact]
    public async Task A_message_over_the_cap_is_refused_with_the_reason_message_too_big()
    {
        var served = Task.Run(async () =>
        {
            var context = await Listener.GetContextAsync();
            var upgrade = await context.AcceptWebSocketAsync("eyepop.v1");
            await upgrade.WebSocket.SendAsync(new byte[100], WebSocketMessageType.Binary, true, default);
            var answer = await upgrade.WebSocket.ReceiveAsync(new byte[16], default);
            return answer.CloseStatusDescription;
        });

        await using var socket = Reported.Ok(await new ClientWebSocketFactory(TimeProvider.System, maxMessageBytes: 99).ConnectAsync(ServerUrl, null, default));
        await socket.ReceiveAsync(default).WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal("message_too_big", await served.WaitAsync(TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public async Task Disposing_a_socket_whose_server_vanished_does_not_throw()
    {
        var served = Task.Run(async () =>
        {
            var context = await Listener.GetContextAsync();
            var upgrade = await context.AcceptWebSocketAsync("eyepop.v1");
            upgrade.WebSocket.Abort();
            context.Response.Abort();
        });
        var socket = Reported.Ok(await new ClientWebSocketFactory(TimeProvider.System).ConnectAsync(ServerUrl, null, default));
        await served.WaitAsync(TimeSpan.FromSeconds(5));

        var failure = await Record.ExceptionAsync(async () => await socket.DisposeAsync());

        Assert.Null(failure);
    }
}
