using EyePop.Protocol;
using Xunit;
using static EyePop.Tests.Rig;
using static EyePop.Tests.Frames;
using static EyePop.Tests.PipelineTestReading;

namespace EyePop.Tests;

public class PipelineCloseTests
{
    [Fact]
    public async Task Close_ends_every_Run_normally_and_reports_the_Pipeline_as_Closed()
    {
        var rig = new Rig();
        var (pipeline, _) = await rig.Open();
        var run = pipeline.Run(LiveUrl);
        var next = run.Messages().GetAsyncEnumerator().MoveNextAsync().AsTask();

        await pipeline.CloseAsync();

        Assert.False(await next);
        Assert.Equal(PipelineState.Closed, pipeline.Status().State);
    }

    [Fact]
    public async Task A_command_or_a_source_after_Close_fails_with_closed()
    {
        var rig = new Rig();
        var (pipeline, _) = await rig.Open();
        await pipeline.CloseAsync();

        var command = await Assert.ThrowsAsync<EyePopException>(() => pipeline.PingAsync());
        var source = await Assert.ThrowsAsync<EyePopException>(async () => { await foreach (var _ in pipeline.Run(UrlSource).Messages()) { } });

        Assert.Equal((ErrorKind.Closed, ErrorKind.Closed), (command.Kind, source.Kind));
    }

    [Fact]
    public async Task Close_during_a_backoff_cancels_the_waiting_connect()
    {
        var rig = new Rig();
        var (pipeline, first) = await rig.Open();
        var run = pipeline.Run(LiveUrl);
        var next = run.Messages().GetAsyncEnumerator().MoveNextAsync().AsTask();
        first.Close(1001, "going away");
        await next;

        await pipeline.CloseAsync().WaitAsync(TimeSpan.FromSeconds(5));

        Assert.False(rig.Time.HasTimerWithin(TimeSpan.FromHours(1)));
        Assert.Single(rig.Sockets.Opened);
    }
}
