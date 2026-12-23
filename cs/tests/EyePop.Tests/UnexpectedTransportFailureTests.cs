using EyePop.Core;
using EyePop.Protocol;
using Xunit;
using static EyePop.Tests.Rig;
using static EyePop.Tests.Frames;
using static EyePop.Tests.PipelineTestReading;

namespace EyePop.Tests;

public class UnexpectedTransportFailureTests
{
    [Fact]
    public async Task An_upgrade_that_never_answers_times_out_and_is_retried_with_backoff()
    {
        var rig = new Rig();
        var (pipeline, first) = await rig.Open();
        var run = pipeline.Run(LiveUrl);
        var messages = run.Messages().GetAsyncEnumerator();
        var next = messages.MoveNextAsync().AsTask();
        rig.Sockets.HangNext();
        first.Close(1001, "going away");
        Assert.True(await next);
        await rig.AdvanceUntilConnect();

        await rig.Elapse(TimeSpan.FromSeconds(31));

        var retry = Assert.IsType<ReconnectingMessage>(await messages.NextAsync());
        Assert.Equal(ErrorKind.ConnectionFailed.ToWire(), retry.Cause.Kind);
        Assert.Equal(2, retry.Attempt);
    }

    [Fact]
    public async Task A_transport_that_throws_something_unexpected_is_retried_not_lost()
    {
        var rig = new Rig();
        var (pipeline, first) = await rig.Open();
        var run = pipeline.Run(LiveUrl);
        var messages = run.Messages().GetAsyncEnumerator();
        var next = messages.MoveNextAsync().AsTask();
        rig.Sockets.BreakNext();
        first.Close(1001, "going away");
        Assert.True(await next);
        await rig.AdvanceUntilConnect();

        var retry = Assert.IsType<ReconnectingMessage>(await messages.NextAsync());

        Assert.Equal(ErrorKind.ConnectionFailed.ToWire(), retry.Cause.Kind);
    }

    [Fact]
    public async Task An_exchange_that_throws_something_unexpected_is_attempted_again()
    {
        var rig = new Rig();
        var (pipeline, first) = await rig.Open(exchange: true);
        var run = pipeline.Run(LiveUrl);
        var messages = run.Messages().GetAsyncEnumerator();
        var next = messages.MoveNextAsync().AsTask();
        rig.Exchange.BreakNext();
        // Two reconnecting messages follow, and an unread one is replaced: the reader takes the first before the second is made.
        var release = new TaskCompletionSource();
        rig.Exchange.Hold = release.Task;
        first.Close(1008, "credential_expired");
        Assert.True(await next.WaitAsync(TimeSpan.FromSeconds(5)));
        release.SetResult();

        var retry = Assert.IsType<ReconnectingMessage>(await messages.NextAsync());
        await rig.AdvanceUntilConnect();
        await rig.Sockets.Socket(1);

        Assert.Equal(ErrorKind.ConnectionFailed.ToWire(), retry.Cause.Kind);
        // The first exchange, the one that threw, and the retry: the forced exchange is still owed.
        Assert.Equal(3, rig.Exchange.Calls);
    }

    [Fact]
    public async Task A_socket_whose_receive_throws_something_unexpected_is_replaced()
    {
        var rig = new Rig();
        var (pipeline, first) = await rig.Open();
        var run = pipeline.Run(LiveUrl);
        var messages = run.Messages().GetAsyncEnumerator();
        var next = messages.MoveNextAsync().AsTask();
        await Eventually.True(() => first.ReceiveCalls > first.Received);

        // The receive that is pending returns this message; the next one throws.
        first.ThrowOnReceive = new InvalidOperationException("a bug in the transport");
        first.Say(Rig.Prediction(run.Id, 1));

        Assert.True(await next);
        Assert.IsType<PredictionMessage>(messages.Current);
        Assert.IsType<ReconnectingMessage>(await messages.NextAsync());
    }
}
