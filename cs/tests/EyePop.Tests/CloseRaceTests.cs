using EyePop.Core;
using EyePop.Protocol;
using Xunit;
using static EyePop.Tests.Rig;
using static EyePop.Tests.Frames;
using static EyePop.Tests.PipelineTestReading;

namespace EyePop.Tests;

public class CloseRaceTests
{
    [Fact]
    public async Task Close_cannot_hang_on_a_socket_that_never_finishes_sending()
    {
        var rig = new Rig();
        var (pipeline, socket) = await rig.Open();
        socket.BlockSends = true;

        var closing = pipeline.CloseAsync();
        await Eventually.True(() => socket.BlockedSends == 1);
        Assert.False(closing.IsCompleted);
        await rig.Elapse(TimeSpan.FromSeconds(6));

        await closing.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(socket.Disposed);
    }

    [Fact]
    public async Task Close_flushes_quit_before_it_closes_the_socket()
    {
        var rig = new Rig();
        var (pipeline, socket) = await rig.Open();

        await pipeline.CloseAsync();

        Assert.Equal("quit", Type(socket.SentJson.Last()));
        Assert.True(socket.Disposed);
    }

    [Fact]
    public async Task A_socket_that_opens_after_Close_is_closed_before_Close_returns()
    {
        var rig = new Rig();
        var release = new TaskCompletionSource();
        rig.Sockets.Hold = release.Task;
        using var cancel = new CancellationTokenSource();
        var connecting = Pipeline.ConnectAsync(Rig.EmptyPop, Rig.LocalConfig, rig.Deps(), cancel.Token);
        await Eventually.True(() => rig.Sockets.Attempts == 1);

        cancel.Cancel();
        // The connect attempt sees the Pipeline closing only once Close has begun; a socket released earlier would be a live one.
        await Eventually.True(() => rig.Sockets.LastToken.IsCancellationRequested);
        release.SetResult();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => connecting);

        var late = rig.Sockets.Opened.Single();
        Assert.True(late.Disposed);
        Assert.Empty(late.Sent);
    }

    [Fact]
    public async Task Close_during_a_resend_delay_does_not_wait_for_it()
    {
        var rig = new Rig();
        var (pipeline, socket) = await rig.Open();
        var run = pipeline.Run(LiveUrl);
        var messages = run.Messages().GetAsyncEnumerator();
        var next = messages.MoveNextAsync().AsTask();
        var setSource = await socket.SentOfType("setSource");
        socket.Say(new { type = "end", id = Rig.Id(setSource), reason = "eos" });
        await Eventually.True(() => rig.Time.HasTimerWithin(TimeSpan.FromSeconds(2)));
        Assert.True(await next);
        Assert.IsType<RetryingMessage>(messages.Current);

        await pipeline.CloseAsync().WaitAsync(TimeSpan.FromSeconds(5));

        Assert.False(await messages.MoveNextAsync());
    }

    [Fact]
    public async Task A_socket_that_already_failed_is_closed_at_once_when_the_Pipeline_goes_idle_even_if_its_writer_is_stuck()
    {
        var rig = new Rig();
        var (pipeline, socket) = await rig.Open();
        socket.BlockSends = true;
        var ping = pipeline.PingAsync().ContinueWith(_ => { });
        await Eventually.True(() => socket.BlockedSends == 1);

        socket.Close(1008, "unexpected_bytes");
        await ping;
        await Eventually.True(() => pipeline.Status().State == PipelineState.Idle);

        // No time passes: a drain of the dead socket would hold Close for the drain limit.
        await pipeline.CloseAsync().WaitAsync(TimeSpan.FromSeconds(3));
        Assert.True(socket.Disposed);
    }

    [Fact]
    public async Task A_socket_is_closed_when_the_core_choked_on_its_open()
    {
        var rig = new Rig();
        rig.Sockets.OnConnected = rig.Time.ThrowOnNextNow;
        using var cancel = new CancellationTokenSource();
        var connecting = Pipeline.ConnectAsync(Rig.EmptyPop, Rig.LocalConfig, rig.Deps(), cancel.Token);

        var first = await rig.Sockets.Socket(0);

        await Eventually.True(() => first.Disposed);
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => connecting);
    }
}
