using EyePop.Protocol;
using Xunit;
using static EyePop.Tests.Rig;
using static EyePop.Tests.Frames;
using static EyePop.Tests.PipelineTestReading;

namespace EyePop.Tests;

/// <summary>Many reconnects in a row leak neither sockets nor background tasks.</summary>
public class ReconnectSoakTests
{
    private static async Task<(Rig, Pipeline)> AfterTwentyFiveReconnects()
    {
        var rig = new Rig();
        var (pipeline, socket) = await rig.Open();
        var job = pipeline.SetSource(LiveUrl);
        _ = job.Messages().GetAsyncEnumerator().MoveNextAsync();

        for (var i = 1; i <= 25; i++)
        {
            socket.Close(1001, "going away");
            socket = await rig.ReconnectAsync();
        }

        await Eventually.True(() => rig.Sockets.Opened.Count(s => s.Disposed) == 25 && pipeline.BackgroundTasks <= 4);
        return (rig, pipeline);
    }

    [Fact]
    public async Task Many_reconnects_leave_only_the_newest_socket_open()
    {
        var (rig, _) = await AfterTwentyFiveReconnects();

        Assert.Equal(26, rig.Sockets.Opened.Count);
        Assert.Equal(25, rig.Sockets.Opened.Count(s => s.Disposed));
    }

    [Fact]
    public async Task Many_reconnects_leave_a_flat_number_of_background_tasks()
    {
        var (_, pipeline) = await AfterTwentyFiveReconnects();

        Assert.InRange(pipeline.BackgroundTasks, 0, 4);
    }

    [Fact]
    public async Task Status_counts_every_reconnect()
    {
        var (_, pipeline) = await AfterTwentyFiveReconnects();

        Assert.Equal(25, pipeline.Status().Reconnects);
    }
}
