using EyePop.Protocol;
using Xunit;
using static EyePop.Tests.Rig;
using static EyePop.Tests.Frames;
using static EyePop.Tests.PipelineTestReading;

namespace EyePop.Tests;

/// <summary>CloseAsync: what it ends, what it refuses afterwards and what it cancels.</summary>
public class PipelineCloseTests
{
    [Fact]
    public async Task Close_ends_every_Job_normally()
    {
        var rig = new Rig();
        var (pipeline, _) = await rig.Open();
        var job = pipeline.SetSource(LiveUrl);
        var next = job.Messages().GetAsyncEnumerator().MoveNextAsync().AsTask();

        await pipeline.CloseAsync();

        Assert.False(await next);
    }

    [Fact]
    public async Task Close_reports_the_Pipeline_as_Closed()
    {
        var rig = new Rig();
        var (pipeline, _) = await rig.Open();

        await pipeline.CloseAsync();

        Assert.Equal(PipelineState.Closed, pipeline.Status().State);
    }

    [Fact]
    public async Task A_command_after_Close_fails_with_closed()
    {
        var rig = new Rig();
        var (pipeline, _) = await rig.Open();
        await pipeline.CloseAsync();

        var error = await Assert.ThrowsAsync<EyePopException>(() => pipeline.PingAsync());

        Assert.Equal(ErrorKind.Closed, error.Kind);
    }

    [Fact]
    public async Task A_source_after_Close_fails_with_closed()
    {
        var rig = new Rig();
        var (pipeline, _) = await rig.Open();
        await pipeline.CloseAsync();

        var error = await Assert.ThrowsAsync<EyePopException>(async () => { await foreach (var _ in pipeline.SetSource(Url).Messages()) { } });

        Assert.Equal(ErrorKind.Closed, error.Kind);
    }

    [Fact]
    public async Task Close_during_a_backoff_cancels_the_waiting_connect()
    {
        var rig = new Rig();
        var (pipeline, first) = await rig.Open();
        var job = pipeline.SetSource(LiveUrl);
        var next = job.Messages().GetAsyncEnumerator().MoveNextAsync().AsTask();
        first.Close(1001, "going away");
        await next;

        await pipeline.CloseAsync().WaitAsync(TimeSpan.FromSeconds(5));

        Assert.False(rig.Time.HasTimerWithin(TimeSpan.FromHours(1)));
        Assert.Single(rig.Sockets.Opened);
    }

    [Fact]
    public async Task A_socket_that_opens_after_Close_is_closed_again()
    {
        var rig = new Rig();
        var release = new TaskCompletionSource();
        rig.Sockets.Hold = release.Task;
        using var cancel = new CancellationTokenSource();
        var connecting = Pipeline.ConnectAsync(Rig.LocalConfig, Rig.EmptyPop, rig.Deps(), cancel.Token);
        await Eventually.True(() => rig.Sockets.Attempts == 1);

        cancel.Cancel();
        // The connect attempt sees the Pipeline closing only once Close has begun; a socket released earlier would be a live one.
        await Eventually.True(() => rig.Sockets.LastToken.IsCancellationRequested);
        release.SetResult();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => connecting);

        var late = await rig.Sockets.Socket(0);
        await Eventually.True(() => late.Disposed);
        Assert.Empty(late.Sent);
    }
}
