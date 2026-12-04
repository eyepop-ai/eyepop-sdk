using EyePop.Protocol;
using Xunit;
using static EyePop.Tests.Rig;
using static EyePop.Tests.Frames;
using static EyePop.Tests.PipelineTestReading;

namespace EyePop.Tests;

/// <summary>Connecting: the key exchange, the first setPop, and what a failed or cancelled connect leaves behind.</summary>
public class PipelineConnectTests
{
    [Fact]
    public async Task Status_carries_the_Pipeline_id()
    {
        var rig = new Rig();
        var (pipeline, _) = await rig.Open();

        Assert.Equal(pipeline.Id, pipeline.Status().Id);
    }

    [Fact]
    public async Task Connect_sets_the_pop_and_returns_when_the_server_answers()
    {
        var rig = new Rig();
        var connecting = Pipeline.ConnectAsync(Rig.LocalConfig, Rig.EmptyPop, rig.Deps());
        var socket = await rig.Sockets.Socket(0);

        Assert.False(connecting.IsCompleted);
        await Rig.Answer(socket, "setPop");

        await using var pipeline = await connecting;
        Assert.Equal(PipelineState.Open, pipeline.Status().State);
        Assert.False(string.IsNullOrEmpty(pipeline.Id));
    }

    [Fact]
    public async Task Connect_exchanges_the_key_and_gives_the_token_to_the_socket()
    {
        var rig = new Rig();
        var connecting = Pipeline.ConnectAsync(Rig.LocalConfig, Rig.EmptyPop, rig.Deps(exchange: true));

        var socket = await rig.Sockets.Socket(0);
        await Rig.Answer(socket, "setPop");
        await using var pipeline = await connecting;

        Assert.Equal("jwt-1", socket.Jwt);
        Assert.Equal(1, rig.Exchange.Calls);
    }

    [Fact]
    public async Task Connect_fails_with_command_rejected_when_the_server_refuses_the_pop()
    {
        var rig = new Rig();
        var connecting = Pipeline.ConnectAsync(Rig.LocalConfig, Rig.EmptyPop, rig.Deps());
        var socket = await rig.Sockets.Socket(0);
        var setPop = await socket.SentOfType("setPop");

        socket.Say(new { type = "error", id = Rig.Id(setPop), error = "bad_pop", message = "no" });

        var error = await Assert.ThrowsAsync<EyePopException>(() => connecting);
        Assert.Equal(ErrorKind.CommandRejected, error.Kind);
        Assert.Equal("bad_pop", error.Error);
    }

    [Fact]
    public async Task Connect_closes_the_socket_when_the_server_refuses_the_pop()
    {
        var rig = new Rig();
        var connecting = Pipeline.ConnectAsync(Rig.LocalConfig, Rig.EmptyPop, rig.Deps());
        var socket = await rig.Sockets.Socket(0);
        var setPop = await socket.SentOfType("setPop");

        socket.Say(new { type = "error", id = Rig.Id(setPop), error = "bad_pop", message = "no" });

        await Assert.ThrowsAsync<EyePopException>(() => connecting);
        await Eventually.True(() => socket.Disposed);
    }

    [Fact]
    public async Task Connect_fails_with_exchange_failed_when_the_key_is_refused()
    {
        var rig = new Rig();
        rig.Exchange.FailNext(401);

        var error = await Assert.ThrowsAsync<EyePopException>(() =>
            Pipeline.ConnectAsync(Rig.LocalConfig, Rig.EmptyPop, rig.Deps(exchange: true)));

        Assert.Equal(ErrorKind.ExchangeFailed, error.Kind);
        Assert.Equal(401, error.Status);
        Assert.Empty(rig.Sockets.Opened);
    }

    [Fact]
    public async Task Connect_stops_and_cleans_up_when_cancelled_while_the_server_is_silent()
    {
        var rig = new Rig();
        using var cancel = new CancellationTokenSource();
        var connecting = Pipeline.ConnectAsync(Rig.LocalConfig, Rig.EmptyPop, rig.Deps(), cancel.Token);
        var socket = await rig.Sockets.Socket(0);
        await socket.SentOfType("setPop");

        cancel.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => connecting);
        await Eventually.True(() => socket.Disposed);
    }
}
