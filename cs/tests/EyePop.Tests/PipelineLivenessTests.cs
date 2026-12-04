using EyePop.Protocol;
using Xunit;
using static EyePop.Tests.Rig;
using static EyePop.Tests.Frames;
using static EyePop.Tests.PipelineTestReading;

namespace EyePop.Tests;

/// <summary>A socket that goes quiet is probed with a ping and closed when it stays quiet.</summary>
public class PipelineLivenessTests
{
    private static async Task<(Rig, FakeSocket)> SilentLiveSocket()
    {
        var rig = new Rig();
        var (pipeline, socket) = await rig.Open();
        var job = pipeline.SetSource(LiveUrl);
        _ = job.Messages().GetAsyncEnumerator().MoveNextAsync();
        // The reader is waiting for a frame: only then does a quiet socket count.
        await Eventually.True(() => socket.ReceiveCalls > socket.Received);
        return (rig, socket);
    }

    [Fact]
    public async Task A_socket_silent_for_30_seconds_is_probed_with_a_liveness_ping()
    {
        var (rig, socket) = await SilentLiveSocket();

        await rig.Elapse(TimeSpan.FromSeconds(31));

        Assert.Equal("liveness", Rig.Id(await socket.SentOfType("ping")));
    }

    [Fact]
    public async Task A_socket_that_stays_silent_after_the_probe_is_closed_and_reconnected()
    {
        var (rig, socket) = await SilentLiveSocket();
        await rig.Elapse(TimeSpan.FromSeconds(31));
        await socket.SentOfType("ping");

        await rig.Elapse(TimeSpan.FromSeconds(31));

        await rig.AdvanceUntilConnect();
        await rig.Sockets.Socket(1);
        Assert.True(socket.Disposed);
    }

    [Fact]
    public async Task A_wall_clock_jump_does_not_fail_a_socket_that_is_only_quiet_for_a_moment()
    {
        var rig = new Rig();
        var (pipeline, first) = await rig.Open();
        var job = pipeline.SetSource(LiveUrl);
        _ = job.Messages().GetAsyncEnumerator().MoveNextAsync();
        await Eventually.True(() => first.ReceiveCalls > first.Received);

        rig.Time.JumpWallClock(TimeSpan.FromMinutes(2));
        await rig.Elapse(TimeSpan.FromSeconds(31));
        await first.SentOfType("ping");

        Assert.Single(rig.Sockets.Opened);
        Assert.Equal(PipelineState.Open, pipeline.Status().State);
    }
}
