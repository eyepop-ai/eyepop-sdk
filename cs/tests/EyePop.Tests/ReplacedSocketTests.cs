using EyePop.Core;
using EyePop.Protocol;
using Xunit;
using static EyePop.Tests.Rig;
using static EyePop.Tests.Frames;
using static EyePop.Tests.PipelineTestReading;

namespace EyePop.Tests;

/// <summary>What a socket that was replaced can still say or do: nothing that reaches the new socket.</summary>
public class ReplacedSocketTests
{
    [Fact]
    public async Task A_message_a_replaced_socket_still_delivers_is_dropped()
    {
        var rig = new Rig();
        rig.Sockets.NextIgnoresToken = true;
        var (pipeline, first) = await rig.Open();
        var job = pipeline.SetSource(LiveUrl);
        var messages = job.Messages().GetAsyncEnumerator();
        var next = messages.MoveNextAsync().AsTask();
        await first.SentOfType("setSource");
        first.FailSends = true;
        pipeline.PingAsync().ContinueWith(_ => { }).Ignore();
        Assert.True(await next);
        Assert.IsType<Reconnecting>(messages.Current);
        await rig.AdvanceUntilConnect();
        var second = await rig.Sockets.Socket(1);
        await Rig.Answer(second, "setPop");
        Assert.IsType<Reconnected>(await messages.NextAsync());

        first.Say(Rig.Prediction(job.Id, 99));
        second.Say(Rig.Prediction(job.Id, 1));

        var prediction = Assert.IsType<PredictionMessage>(await messages.NextAsync());
        Assert.Equal(1, prediction.Prediction.Timestamp);
    }

    [Fact]
    public async Task A_failure_a_replaced_socket_reports_late_does_not_end_the_new_one()
    {
        var rig = new Rig();
        rig.Sockets.NextIgnoresToken = true;
        var (pipeline, first) = await rig.Open();
        var job = pipeline.SetSource(LiveUrl);
        var messages = job.Messages().GetAsyncEnumerator();
        var next = messages.MoveNextAsync().AsTask();
        await first.SentOfType("setSource");
        first.FailSends = true;
        pipeline.PingAsync().ContinueWith(_ => { }).Ignore();
        Assert.True(await next);
        await rig.AdvanceUntilConnect();
        var second = await rig.Sockets.Socket(1);
        await Rig.Answer(second, "setPop");
        Assert.IsType<Reconnected>(await messages.NextAsync());

        first.Close(1008, "unexpected_bytes");
        second.Say(Rig.Prediction(job.Id, 1));

        Assert.IsType<PredictionMessage>(await messages.NextAsync());
        Assert.Equal(PipelineState.Open, pipeline.Status().State);
    }

    [Fact]
    public async Task A_bug_a_replaced_socket_throws_late_does_not_replace_the_new_socket()
    {
        var rig = new Rig();
        rig.Sockets.NextIgnoresToken = true;
        var (pipeline, first) = await rig.Open();
        var job = pipeline.SetSource(LiveUrl);
        var messages = job.Messages().GetAsyncEnumerator();
        var next = messages.MoveNextAsync().AsTask();
        await first.SentOfType("setSource");
        first.FailSends = true;
        pipeline.PingAsync().ContinueWith(_ => { }).Ignore();
        Assert.True(await next);
        await rig.AdvanceUntilConnect();
        var second = await rig.Sockets.Socket(1);
        await Rig.Answer(second, "setPop");
        Assert.IsType<Reconnected>(await messages.NextAsync());
        var pulled = messages.MoveNextAsync().AsTask();

        first.ThrowOnReceive = new InvalidOperationException("a bug in the old transport");
        var receives = first.ReceiveCalls;
        first.Say(Rig.Prediction(job.Id, 99));
        await Eventually.True(() => first.ReceiveCalls > receives);
        second.Say(Rig.Prediction(job.Id, 1));

        Assert.True(await pulled.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(1, Assert.IsType<PredictionMessage>(messages.Current).Prediction.Timestamp);
        Assert.Equal(PipelineState.Open, pipeline.Status().State);
        Assert.Equal(2, rig.Sockets.Attempts);
    }
}
