using EyePop.Protocol;
using Xunit;
using static EyePop.Tests.Rig;
using static EyePop.Tests.Frames;
using static EyePop.Tests.PipelineTestReading;

namespace EyePop.Tests;

public class ReconnectSoakTests
{
    [Fact]
    public async Task Many_reconnects_are_counted_and_leave_only_the_newest_socket_and_a_flat_number_of_background_tasks()
    {
        var rig = new Rig();
        var (pipeline, socket) = await rig.Open();
        var run = pipeline.Run(LiveUrl);
        _ = run.Messages().GetAsyncEnumerator().MoveNextAsync();

        for (var i = 1; i <= 25; i++)
        {
            socket.Close(1001, "going away");
            socket = await rig.ReconnectAsync();
        }

        await Eventually.True(() => rig.Sockets.Opened.Count(s => s.Disposed) == 25 && pipeline.BackgroundTasks <= 4);
        Assert.Equal(26, rig.Sockets.Opened.Count);
        Assert.Equal(25, rig.Sockets.Opened.Count(s => s.Disposed));
        Assert.InRange(pipeline.BackgroundTasks, 0, 4);
        Assert.Equal(25, pipeline.Status().Reconnects);
    }
}
