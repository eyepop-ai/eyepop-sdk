using EyePop.Core;
using EyePop.Protocol;
using EyePop.Shell;
using Xunit;
using static EyePop.Tests.Rig;
using static EyePop.Tests.Frames;
using static EyePop.Tests.PipelineTestReading;

namespace EyePop.Tests;

public class ReadBufferingTests
{
    [Fact]
    public async Task A_disposed_Run_does_not_stall_the_Runs_that_are_read()
    {
        var rig = new Rig();
        var (pipeline, socket) = await rig.Open();
        var abandoned = pipeline.Open(Url);
        var read = pipeline.Run(Url);
        var messages = read.Messages().GetAsyncEnumerator();
        var next = messages.MoveNextAsync().AsTask();

        await abandoned.DisposeAsync();
        for (var i = 0; i < 300; i++) socket.Say(Rig.Prediction(abandoned.Id, i));
        socket.Say(Rig.Prediction(read.Id, 7));

        Assert.True(await next.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(0, abandoned.Buffered);
    }

    [Fact]
    public async Task A_Run_whose_reader_stopped_does_not_stall_the_Runs_that_are_read_and_buffers_nothing_more()
    {
        var rig = new Rig();
        var (pipeline, socket) = await rig.Open();
        var left = pipeline.Open(Url);
        var read = pipeline.Run(Url);
        var leftMessages = left.Read(default).GetAsyncEnumerator();
        var leftNext = leftMessages.MoveNextAsync().AsTask();
        socket.Say(Rig.Prediction(left.Id, 0));
        Assert.True(await leftNext);
        await leftMessages.DisposeAsync();
        var messages = read.Messages().GetAsyncEnumerator();
        var next = messages.MoveNextAsync().AsTask();

        for (var i = 0; i < 300; i++) socket.Say(Rig.Prediction(left.Id, i));
        socket.Say(Rig.Prediction(read.Id, 7));

        Assert.True(await next.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(0, left.Buffered);
    }

    [Fact]
    public async Task A_Run_that_ends_its_enumeration_no_longer_makes_the_reader_run()
    {
        var rig = new Rig();
        var (pipeline, socket) = await rig.Open();
        var run = pipeline.Run(Url);
        var other = pipeline.Run(Url);
        var messages = run.Messages().GetAsyncEnumerator();
        var next = messages.MoveNextAsync().AsTask();
        socket.Say(Rig.Prediction(run.Id, 0));
        Assert.True(await next);
        await Eventually.True(() => socket.ReceiveCalls == socket.Received + 1);
        await messages.DisposeAsync();
        var before = socket.Received;
        // The receive that was already pending takes one more message; after that the reader waits.
        socket.Say(Rig.Prediction(other.Id, 1));
        await Eventually.True(() => socket.Received == before + 1);
        socket.Say(Rig.Prediction(other.Id, 2));
        // Nothing reports the read loop deciding not to read, so a receive it should not start can only be waited for.
        await Eventually.Settle();

        Assert.Equal(before + 1, socket.Received);
    }

    [Fact]
    public async Task A_Run_that_filled_its_buffer_and_is_then_disposed_lets_the_reader_run_again()
    {
        var rig = new Rig();
        var (pipeline, socket) = await rig.Open();
        var stalled = pipeline.Run(Url);
        var read = pipeline.Run(Url);
        var messages = read.Messages().GetAsyncEnumerator();
        var next = messages.MoveNextAsync().AsTask();
        var before = socket.Received;
        for (var i = 0; i < 300; i++) socket.Say(Rig.Prediction(stalled.Id, i));
        await Eventually.True(() => socket.Received - before == 256);
        socket.Say(Rig.Prediction(read.Id, 7));
        await Eventually.Settle();
        Assert.False(next.IsCompleted);

        await stalled.DisposeAsync();

        Assert.True(await next.WaitAsync(TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public async Task The_reader_does_not_read_while_nothing_is_pulled_and_no_command_waits()
    {
        var rig = new Rig();
        var (pipeline, socket) = await rig.Open();
        var run = pipeline.Run(Url);
        var before = socket.Received;
        for (var i = 0; i < 3; i++) socket.Say(Rig.Prediction(run.Id, i));

        await Eventually.Settle();

        Assert.Equal(before, socket.Received);
        var messages = run.Messages().GetAsyncEnumerator();
        Assert.Equal(3, (await Take(messages, 3)).Count);
        await messages.DisposeAsync();
    }

    [Fact]
    public async Task A_Run_nobody_reads_stalls_the_reader_at_256_buffered_messages()
    {
        var rig = new Rig();
        var (pipeline, socket) = await rig.Open();
        var pulled = pipeline.Run(Url);
        var stalled = pipeline.Run(Url);
        _ = pulled.Messages().GetAsyncEnumerator().MoveNextAsync();
        var before = socket.Received;
        for (var i = 0; i < 300; i++) socket.Say(Rig.Prediction(stalled.Id, i));

        await Eventually.True(() => socket.Received - before == 256);
        await Eventually.Settle();

        Assert.Equal(256, socket.Received - before);
    }

    [Fact]
    public async Task A_stalled_Run_delivers_every_buffered_message_in_order_once_read()
    {
        var rig = new Rig();
        var (pipeline, socket) = await rig.Open();
        var pulled = pipeline.Run(Url);
        var stalled = pipeline.Run(Url);
        var pulling = pulled.Messages().GetAsyncEnumerator().MoveNextAsync().AsTask();
        var before = socket.Received;
        for (var i = 0; i < 300; i++) socket.Say(Rig.Prediction(stalled.Id, i));
        await Eventually.True(() => socket.Received - before == 256);

        var timestamps = await TimestampsOf(stalled, 300);

        Assert.Equal(Enumerable.Range(0, 300).Select(i => (long?)i), timestamps);
    }

    [Fact]
    public async Task Reading_a_stalled_Run_lets_the_reader_take_every_remaining_message()
    {
        var rig = new Rig();
        var (pipeline, socket) = await rig.Open();
        var pulled = pipeline.Run(Url);
        var stalled = pipeline.Run(Url);
        var pulling = pulled.Messages().GetAsyncEnumerator().MoveNextAsync().AsTask();
        var before = socket.Received;
        for (var i = 0; i < 300; i++) socket.Say(Rig.Prediction(stalled.Id, i));
        await Eventually.True(() => socket.Received - before == 256);

        await TimestampsOf(stalled, 300);

        Assert.Equal(300, socket.Received - before);
        socket.Say(Rig.Prediction(pulled.Id, 1));
        Assert.True(await pulling);
    }

    [Fact]
    public async Task More_than_256_retries_of_an_unread_Run_leave_another_Run_readable()
    {
        var (rig, socket, live, other) = await OpenLiveAndOther();
        var messages = other.Messages().GetAsyncEnumerator();

        for (var i = 0; i < 300; i++)
        {
            socket.Say(End(live.Id, "no route"));
            socket.Say(Rig.Prediction(other.Id, i));
            await messages.NextAsync();
            await Resend(rig, socket, i);
        }

        Assert.Equal(1, live.Buffered);
    }

    [Fact]
    public async Task An_unread_Run_delivers_only_its_newest_retry_after_the_messages_that_came_before_it()
    {
        var (rig, socket, live, other) = await OpenLiveAndOther();
        var others = other.Messages().GetAsyncEnumerator();
        socket.Say(End(live.Id, "first"));
        socket.Say(Rig.Prediction(other.Id, 0));
        await others.NextAsync();
        await Resend(rig, socket, 0);
        socket.Say(Rig.Prediction(live.Id, 1));
        socket.Say(End(live.Id, "second"));
        socket.Say(Rig.Prediction(other.Id, 2));
        await others.NextAsync();

        var messages = live.Read(default).GetAsyncEnumerator();
        var taken = await Take(messages, 2);

        Assert.IsType<PredictionMessage>(taken[0]);
        Assert.Equal("second", Assert.IsType<RetryingMessage>(taken[1]).Message);
        Assert.Equal(0, live.Buffered);
    }

    [Fact]
    public async Task A_reader_that_keeps_up_gets_every_retry()
    {
        var (rig, socket, live, _) = await OpenLiveAndOther();
        var messages = live.Read(default).GetAsyncEnumerator();
        var texts = new List<string?>();

        for (var i = 0; i < 3; i++)
        {
            socket.Say(End(live.Id, $"failure {i}"));
            texts.Add(Assert.IsType<RetryingMessage>(await messages.NextAsync()).Message);
            await Resend(rig, socket, i);
        }

        Assert.Equal(["failure 0", "failure 1", "failure 2"], texts);
    }

    // A short cap, so that one step of time is enough for every resend.
    private static async Task<(Rig, FakeSocket, RunFeed Live, Run Other)> OpenLiveAndOther()
    {
        var rig = new Rig();
        var (pipeline, socket) = await rig.Open(settings: new Settings { CapDelay = TimeSpan.FromSeconds(1) });
        var live = pipeline.Open(LiveUrl);
        var other = pipeline.Run(Url);
        await socket.SentOfType("setSource", 1);
        return (rig, socket, live, other);
    }

    private static object End(string id, string message) => new { type = "end", id, reason = "error", message };

    // The first two setSource frames open the sources; each later one is a resend.
    private static async Task Resend(Rig rig, FakeSocket socket, int earlier)
    {
        await rig.Elapse(TimeSpan.FromSeconds(1));
        await socket.SentOfType("setSource", earlier + 2);
    }
}
