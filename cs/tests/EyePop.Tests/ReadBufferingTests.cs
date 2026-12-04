using EyePop.Core;
using EyePop.Protocol;
using Xunit;
using static EyePop.Tests.Rig;
using static EyePop.Tests.Frames;
using static EyePop.Tests.PipelineTestReading;

namespace EyePop.Tests;

/// <summary>A Job nobody reads never stalls the Jobs that are read, and the reader runs only while someone wants messages.</summary>
public class ReadBufferingTests
{
    [Fact]
    public async Task A_disposed_Job_does_not_stall_the_Jobs_that_are_read()
    {
        var rig = new Rig();
        var (pipeline, socket) = await rig.Open();
        var abandoned = pipeline.SetSource(Url);
        var read = pipeline.SetSource(Url);
        var messages = read.Messages().GetAsyncEnumerator();
        var next = messages.MoveNextAsync().AsTask();

        await abandoned.DisposeAsync();
        for (var i = 0; i < 300; i++) socket.Say(Rig.Prediction(abandoned.Id, i));
        socket.Say(Rig.Prediction(read.Id, 7));

        Assert.True(await next.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(0, abandoned.Buffered);
    }

    [Fact]
    public async Task A_Job_whose_reader_stopped_does_not_stall_the_Jobs_that_are_read_and_buffers_nothing_more()
    {
        var rig = new Rig();
        var (pipeline, socket) = await rig.Open();
        var left = pipeline.SetSource(Url);
        var read = pipeline.SetSource(Url);
        var leftMessages = left.Messages().GetAsyncEnumerator();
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
    public async Task A_Job_that_ends_its_enumeration_no_longer_makes_the_reader_run()
    {
        var rig = new Rig();
        var (pipeline, socket) = await rig.Open();
        var job = pipeline.SetSource(Url);
        var other = pipeline.SetSource(Url);
        var messages = job.Messages().GetAsyncEnumerator();
        var next = messages.MoveNextAsync().AsTask();
        socket.Say(Rig.Prediction(job.Id, 0));
        Assert.True(await next);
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
    public async Task A_Job_that_filled_its_buffer_and_is_then_disposed_lets_the_reader_run_again()
    {
        var rig = new Rig();
        var (pipeline, socket) = await rig.Open();
        var stalled = pipeline.SetSource(Url);
        var read = pipeline.SetSource(Url);
        var messages = read.Messages().GetAsyncEnumerator();
        var next = messages.MoveNextAsync().AsTask();
        var before = socket.Received;
        for (var i = 0; i < 300; i++) socket.Say(Rig.Prediction(stalled.Id, i));
        await Eventually.True(() => socket.Received - before == 256);
        socket.Say(Rig.Prediction(read.Id, 7));
        // Nothing reports the read loop deciding not to read, so a receive it should not start can only be waited for.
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
        var job = pipeline.SetSource(Url);
        var before = socket.Received;
        for (var i = 0; i < 3; i++) socket.Say(Rig.Prediction(job.Id, i));

        // Nothing reports the read loop deciding not to read, so a receive it should not start can only be waited for.
        await Eventually.Settle();

        Assert.Equal(before, socket.Received);
        var messages = job.Messages().GetAsyncEnumerator();
        Assert.Equal(3, (await Take(messages, 3)).Count);
        await messages.DisposeAsync();
    }

    [Fact]
    public async Task A_Job_nobody_reads_stalls_the_reader_at_256_buffered_messages()
    {
        var rig = new Rig();
        var (pipeline, socket) = await rig.Open();
        var pulled = pipeline.SetSource(Url);
        var stalled = pipeline.SetSource(Url);
        _ = pulled.Messages().GetAsyncEnumerator().MoveNextAsync();
        var before = socket.Received;
        for (var i = 0; i < 300; i++) socket.Say(Rig.Prediction(stalled.Id, i));

        await Eventually.True(() => socket.Received - before == 256);
        // Nothing reports the read loop deciding not to read, so a receive it should not start can only be waited for.
        await Eventually.Settle();

        Assert.Equal(256, socket.Received - before);
    }

    [Fact]
    public async Task A_stalled_Job_delivers_every_buffered_message_in_order_once_read()
    {
        var rig = new Rig();
        var (pipeline, socket) = await rig.Open();
        var pulled = pipeline.SetSource(Url);
        var stalled = pipeline.SetSource(Url);
        var pulling = pulled.Messages().GetAsyncEnumerator().MoveNextAsync().AsTask();
        var before = socket.Received;
        for (var i = 0; i < 300; i++) socket.Say(Rig.Prediction(stalled.Id, i));
        await Eventually.True(() => socket.Received - before == 256);

        var timestamps = await TimestampsOf(stalled, 300);

        Assert.Equal(Enumerable.Range(0, 300).Select(i => (long?)i), timestamps);
    }

    [Fact]
    public async Task Reading_a_stalled_Job_lets_the_reader_take_every_remaining_message()
    {
        var rig = new Rig();
        var (pipeline, socket) = await rig.Open();
        var pulled = pipeline.SetSource(Url);
        var stalled = pipeline.SetSource(Url);
        var pulling = pulled.Messages().GetAsyncEnumerator().MoveNextAsync().AsTask();
        var before = socket.Received;
        for (var i = 0; i < 300; i++) socket.Say(Rig.Prediction(stalled.Id, i));
        await Eventually.True(() => socket.Received - before == 256);

        await TimestampsOf(stalled, 300);

        Assert.Equal(300, socket.Received - before);
        socket.Say(Rig.Prediction(pulled.Id, 1));
        Assert.True(await pulling);
    }
}
