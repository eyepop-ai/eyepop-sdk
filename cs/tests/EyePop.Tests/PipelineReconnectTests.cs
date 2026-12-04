using EyePop.Protocol;
using Xunit;
using static EyePop.Tests.Rig;
using static EyePop.Tests.Frames;
using static EyePop.Tests.PipelineTestReading;

namespace EyePop.Tests;

/// <summary>A socket that closes: the replay on the next socket, the token it carries and the wait before it.</summary>
public class PipelineReconnectTests
{
    [Fact]
    public async Task A_reconnect_replays_the_pop_then_every_unended_source()
    {
        var rig = new Rig();
        var (pipeline, first) = await rig.Open();
        var job = pipeline.SetSource(Url);
        _ = job.Messages().GetAsyncEnumerator().MoveNextAsync();
        await first.SentOfType("setSource");

        first.Close(1001, "going away");
        await rig.AdvanceUntilConnect();
        var second = await rig.Sockets.Socket(1);
        await second.SentOfType("setSource");

        Assert.Equal(new[] { "setPop", "setSource" }, second.SentJson.Select(Type).ToArray());
    }

    [Fact]
    public async Task A_replayed_source_keeps_its_id()
    {
        var rig = new Rig();
        var (pipeline, first) = await rig.Open();
        var job = pipeline.SetSource(Url);
        _ = job.Messages().GetAsyncEnumerator().MoveNextAsync();
        var firstSetSource = await first.SentOfType("setSource");

        first.Close(1001, "going away");
        await rig.AdvanceUntilConnect();
        var second = await rig.Sockets.Socket(1);
        var replayedPop = await second.SentOfType("setPop");
        var replayedSource = await second.SentOfType("setSource");

        Assert.Equal(Rig.Id(firstSetSource), Rig.Id(replayedSource));
        Assert.NotEqual(Rig.Id(replayedPop), Rig.Id(replayedSource));
    }

    [Fact]
    public async Task A_reconnecting_Job_sees_Reconnecting_with_the_close_as_its_cause()
    {
        var rig = new Rig();
        var (pipeline, first) = await rig.Open();
        var job = pipeline.SetSource(Url);
        var messages = job.Messages().GetAsyncEnumerator();
        var next = messages.MoveNextAsync().AsTask();

        first.Close(1001, "going away");

        Assert.True(await next);
        var reconnecting = Assert.IsType<Reconnecting>(messages.Current);
        Assert.Equal(ErrorKind.Closed, reconnecting.Cause.Kind);
        Assert.Equal(1001, reconnecting.Cause.CloseCode);
    }

    [Fact]
    public async Task A_reconnected_Job_sees_Reconnected_once_the_pop_is_answered()
    {
        var rig = new Rig();
        var (pipeline, first) = await rig.Open();
        var job = pipeline.SetSource(Url);
        var messages = job.Messages().GetAsyncEnumerator();
        var next = messages.MoveNextAsync().AsTask();
        first.Close(1001, "going away");
        Assert.True(await next);

        await rig.ReconnectAsync();

        Assert.IsType<Reconnected>((await Take(messages, 1)).Single());
    }

    [Fact]
    public async Task A_reconnect_closes_the_socket_it_replaces()
    {
        var rig = new Rig();
        var (pipeline, first) = await rig.Open();
        _ = pipeline.SetSource(LiveUrl).Messages().GetAsyncEnumerator().MoveNextAsync();

        first.Close(1001, "going away");
        await rig.ReconnectAsync();

        Assert.True(first.Disposed);
    }

    [Fact]
    public async Task Close_1008_credential_expired_exchanges_the_key_again_and_reconnects_at_once()
    {
        var rig = new Rig();
        var (pipeline, first) = await rig.Open(exchange: true);
        var job = pipeline.SetSource(LiveUrl);
        var messages = job.Messages().GetAsyncEnumerator();
        var next = messages.MoveNextAsync().AsTask();

        first.Close(1008, "credential_expired");

        var second = await rig.Sockets.Socket(1);
        Assert.Equal("jwt-2", second.Jwt);
        Assert.Equal(2, rig.Exchange.Calls);
        Assert.True(await next);
    }

    [Fact]
    public async Task A_token_with_time_left_is_kept_across_a_reconnect()
    {
        var rig = new Rig();
        var (pipeline, first) = await rig.Open(exchange: true);
        var job = pipeline.SetSource(LiveUrl);
        var next = job.Messages().GetAsyncEnumerator().MoveNextAsync().AsTask();

        first.Close(1001, "going away");
        await next;
        await rig.AdvanceUntilConnect();

        var second = await rig.Sockets.Socket(1);
        Assert.Equal("jwt-1", second.Jwt);
        Assert.Equal(1, rig.Exchange.Calls);
    }

    [Fact]
    public async Task An_upgrade_503_waits_at_least_Retry_After_before_the_next_attempt()
    {
        var rig = new Rig();
        var (pipeline, first) = await rig.Open();
        var job = pipeline.SetSource(LiveUrl);
        var next = job.Messages().GetAsyncEnumerator().MoveNextAsync().AsTask();
        rig.Sockets.FailNext(503, TimeSpan.FromSeconds(30));
        first.Close(1001, "going away");
        await next;
        await rig.AdvanceUntilConnect();
        await Eventually.True(() => rig.Sockets.Attempts == 2);

        await Eventually.True(() => rig.Time.HasTimerWithin(TimeSpan.FromSeconds(31)));

        Assert.False(rig.Time.HasTimerWithin(TimeSpan.FromSeconds(29)));
        Assert.Equal(2, rig.Sockets.Attempts);
        rig.Time.Advance(TimeSpan.FromSeconds(31));
        await rig.Sockets.Socket(1);
        Assert.Equal(3, rig.Sockets.Attempts);
    }

    [Fact]
    public async Task Status_reports_BackingOff_while_the_Pipeline_waits_to_reconnect()
    {
        var rig = new Rig();
        var (pipeline, first) = await rig.Open();
        var job = pipeline.SetSource(LiveUrl);
        var next = job.Messages().GetAsyncEnumerator().MoveNextAsync().AsTask();

        first.Close(1001, "going away");
        Assert.True(await next);

        Assert.Equal(PipelineState.BackingOff, pipeline.Status().State);
    }
}
