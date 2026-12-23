using EyePop.Core;
using EyePop.Protocol;
using Xunit;
using static EyePop.Tests.Rig;
using static EyePop.Tests.Frames;
using static EyePop.Tests.PipelineTestReading;

namespace EyePop.Tests;

public class ReplacedSocketTests
{
    [Theory]
    [InlineData("delivers a message")]
    [InlineData("reports a failure")]
    [InlineData("throws a bug")]
    public async Task What_a_replaced_socket_does_late_leaves_the_new_one_alone(string late)
    {
        var rig = new Rig();
        rig.Sockets.NextIgnoresToken = true;
        var (pipeline, first) = await rig.Open();
        var run = pipeline.Run(LiveUrl);
        var messages = run.Messages().GetAsyncEnumerator();
        var next = messages.MoveNextAsync().AsTask();
        await first.SentOfType("setSource");
        first.FailSends = true;
        pipeline.PingAsync().ContinueWith(_ => { }).Ignore();
        Assert.True(await next);
        Assert.IsType<ReconnectingMessage>(messages.Current);
        await rig.AdvanceUntilConnect();
        var second = await rig.Sockets.Socket(1);
        await Rig.Answer(second, "setPop");
        Assert.IsType<ReconnectedMessage>(await messages.NextAsync());
        var pulled = messages.MoveNextAsync().AsTask();

        switch (late)
        {
            case "delivers a message":
                first.Say(Rig.Prediction(run.Id, 99));
                break;
            case "reports a failure":
                first.Close(1008, "unexpected_bytes");
                break;
            case "throws a bug":
                first.ThrowOnReceive = new InvalidOperationException("a bug in the old transport");
                var receives = first.ReceiveCalls;
                first.Say(Rig.Prediction(run.Id, 99));
                await Eventually.True(() => first.ReceiveCalls > receives);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(late));
        }
        second.Say(Rig.Prediction(run.Id, 1));

        Assert.True(await pulled.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(1, Assert.IsType<PredictionMessage>(messages.Current).Prediction.Timestamp);
        Assert.Equal(PipelineState.Open, pipeline.Status().State);
        Assert.Equal(2, rig.Sockets.Attempts);
    }
}
