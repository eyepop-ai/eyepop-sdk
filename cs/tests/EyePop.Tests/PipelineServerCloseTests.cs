using EyePop.Protocol;
using Xunit;
using static EyePop.Tests.Rig;
using static EyePop.Tests.Frames;
using static EyePop.Tests.PipelineTestReading;

namespace EyePop.Tests;

/// <summary>What the Pipeline does when the server ends its socket for good, lets it idle out or sends a frame it cannot read.</summary>
public class PipelineServerCloseTests
{
    [Fact]
    public async Task A_close_the_SDK_cannot_retry_ends_every_Job_in_flight_with_closed_and_its_code()
    {
        var rig = new Rig();
        var (pipeline, socket) = await rig.Open();
        var a = pipeline.SetSource(Url);
        var b = pipeline.SetSource(Url);
        var aMessages = a.Messages().GetAsyncEnumerator();
        var next = aMessages.MoveNextAsync().AsTask();

        socket.Close(1008, "unexpected_bytes");

        var error = await Assert.ThrowsAsync<EyePopException>(() => next);
        Assert.Equal(ErrorKind.Closed, error.Kind);
        Assert.Equal(1008, error.CloseCode);
        var other = await Assert.ThrowsAsync<EyePopException>(async () => { await foreach (var _ in b.Messages()) { } });
        Assert.Equal(1008, other.CloseCode);
        Assert.Equal(PipelineState.Idle, pipeline.Status().State);
    }

    [Fact]
    public async Task An_idle_Pipeline_has_no_socket_and_the_next_command_opens_one_and_sets_the_pop_again()
    {
        var rig = new Rig();
        var (pipeline, first) = await rig.Open();
        var job = pipeline.SetSource(Url);
        var messages = job.Messages().GetAsyncEnumerator();
        var started = messages.MoveNextAsync().AsTask();
        first.Say(new { type = "end", id = job.Id, reason = "eos" });
        first.Close(1000, "idle");
        Assert.True(await started);
        await Eventually.True(() => pipeline.Status().State == PipelineState.Idle);
        await messages.DisposeAsync();

        var second = pipeline.SetSource(Url);

        var socket = await rig.Sockets.Socket(1);
        Assert.Equal(new[] { "setPop", "setSource" }, (await Eventually.Sent(socket, 2)).Select(Type).ToArray());
        Assert.Equal(second.Id, Rig.Id(socket.SentJson.Last()));
        Assert.True(first.Disposed);
    }

    [Fact]
    public async Task A_malformed_frame_is_skipped_and_counted_and_the_socket_stays_open()
    {
        var rig = new Rig();
        var (pipeline, socket) = await rig.Open();
        var job = pipeline.SetSource(Url);
        var messages = job.Messages().GetAsyncEnumerator();
        var next = messages.MoveNextAsync().AsTask();

        socket.Say("not json");
        socket.Say(Rig.Prediction(job.Id, 5));

        Assert.True(await next);
        Assert.Equal(1, pipeline.Status().Malformed);
        Assert.NotNull(pipeline.Status().LastMalformed);
        Assert.Equal(PipelineState.Open, pipeline.Status().State);
    }
}
