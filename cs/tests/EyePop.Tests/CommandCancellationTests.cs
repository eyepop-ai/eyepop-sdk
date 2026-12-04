using EyePop.Core;
using EyePop.Protocol;
using Xunit;
using static EyePop.Tests.Rig;
using static EyePop.Tests.Frames;
using static EyePop.Tests.PipelineTestReading;

namespace EyePop.Tests;

/// <summary>A command whose token is cancelled stops being awaited without upsetting the socket.</summary>
public class CommandCancellationTests
{
    [Fact]
    public async Task A_cancelled_command_no_longer_keeps_the_socket_being_read_and_its_late_answer_is_ignored()
    {
        var rig = new Rig();
        var (pipeline, socket) = await rig.Open();
        using var cancel = new CancellationTokenSource();
        var ping = pipeline.PingAsync(cancel.Token);
        var frame = await socket.SentOfType("ping");
        await Eventually.True(() => socket.ReceiveCalls == socket.Received + 1);

        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ping);
        var calls = socket.ReceiveCalls;
        socket.Say(new { type = "pong", id = "unrelated" });
        await Eventually.True(() => socket.Received == calls);
        // Nothing reports the read loop deciding not to read, so a receive it should not start can only be waited for.
        await Eventually.Settle();
        Assert.Equal(calls, socket.ReceiveCalls);

        // A second command makes the reader run again, so the old answer is actually read.
        var second = pipeline.PingAsync();
        var secondFrame = await socket.SentOfType("ping", 1);
        socket.Say(new { type = "pong", id = Rig.Id(frame) });
        socket.Say(new { type = "pong", id = Rig.Id(secondFrame) });
        await second.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.True(ping.IsCanceled);
        Assert.Equal(PipelineState.Open, pipeline.Status().State);
    }

    [Fact]
    public async Task A_command_whose_token_is_already_cancelled_sends_nothing()
    {
        var rig = new Rig();
        var (pipeline, socket) = await rig.Open();
        using var cancel = new CancellationTokenSource();
        cancel.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pipeline.PingAsync(cancel.Token));
        await Flushed(pipeline, socket);

        Assert.DoesNotContain(socket.SentJson, j => Type(j) == "ping");
    }
}
