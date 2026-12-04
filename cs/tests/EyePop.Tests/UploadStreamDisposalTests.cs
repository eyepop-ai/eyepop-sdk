using EyePop.Core;
using EyePop.Protocol;
using Xunit;
using static EyePop.Tests.Rig;
using static EyePop.Tests.Frames;
using static EyePop.Tests.PipelineTestReading;

namespace EyePop.Tests;

/// <summary>The caller's stream is closed exactly once, and a slow or failing Dispose never stalls or fails the Pipeline.</summary>
public class UploadStreamDisposalTests
{
    [Fact]
    public async Task The_stream_of_a_source_is_closed_when_its_Job_ends()
    {
        var rig = new Rig();
        var (pipeline, socket) = await rig.Open();
        var stream = new TrackedStream(10_000);
        var job = pipeline.SetSource(Chunked(() => stream));
        var messages = job.Messages().GetAsyncEnumerator();
        _ = messages.MoveNextAsync();
        await socket.SentOfType("setSource");
        socket.Say(new { type = "send", id = job.Id, credit = 100 });
        await Eventually.True(() => socket.Sent.OfType<BinaryFrame>().Any());

        job.Cancel();
        await socket.SentOfType("stopSource");
        socket.Say(new { type = "end", id = job.Id, reason = "stopped" });

        await Eventually.True(() => stream.Closed);
    }

    [Fact]
    public async Task The_stream_of_a_source_is_closed_when_its_socket_is_replaced()
    {
        var rig = new Rig();
        var (pipeline, socket) = await rig.Open();
        var stream = new TrackedStream(10_000);
        var job = pipeline.SetSource(Chunked(() => stream));
        var next = job.Messages().GetAsyncEnumerator().MoveNextAsync().AsTask();
        await socket.SentOfType("setSource");
        socket.Say(new { type = "send", id = job.Id, credit = 100 });
        await Eventually.True(() => socket.Sent.OfType<BinaryFrame>().Any());

        socket.Close(1001, "going away");
        await next;

        await Eventually.True(() => stream.Closed);
    }

    [Fact]
    public async Task The_stream_of_a_source_is_closed_when_the_Pipeline_closes()
    {
        var rig = new Rig();
        var (pipeline, socket) = await rig.Open();
        var stream = new TrackedStream(10_000);
        var job = pipeline.SetSource(Chunked(() => stream));
        _ = job.Messages().GetAsyncEnumerator().MoveNextAsync();
        await socket.SentOfType("setSource");
        socket.Say(new { type = "send", id = job.Id, credit = 100 });
        await Eventually.True(() => socket.Sent.OfType<BinaryFrame>().Any());

        await pipeline.CloseAsync();

        Assert.True(stream.Closed);
    }

    // A caller's stream whose Dispose blocks must not stall the Pipeline: a command from another thread steps the core under the lock, so it has to return meanwhile.
    private static async Task AssertPipelineAnswersWhileDisposeBlocks(Pipeline pipeline, BlockingDisposeStream stream)
    {
        try
        {
            await Task.Run(() => stream.Entered.Wait(TimeSpan.FromSeconds(5))).WaitAsync(TimeSpan.FromSeconds(10));
            Assert.True(stream.Entered.IsSet);
            // Only the step matters: the ping is never answered, so its task is dropped.
            var command = Task.Run(() => { _ = pipeline.PingAsync(); });
            await command.WaitAsync(TimeSpan.FromSeconds(2));
        }
        finally
        {
            stream.Release.Set();
        }
    }

    private static async Task<(Job, FakeSocket)> UploadInFlight(Pipeline pipeline, FakeSocket socket, BlockingDisposeStream stream)
    {
        var job = pipeline.SetSource(Chunked(() => stream));
        _ = job.Messages().GetAsyncEnumerator().MoveNextAsync();
        await socket.SentOfType("setSource");
        socket.Say(new { type = "send", id = job.Id, credit = 100 });
        await Eventually.True(() => socket.Sent.OfType<BinaryFrame>().Any());
        return (job, socket);
    }

    [Fact]
    public async Task A_stream_whose_Dispose_blocks_does_not_stall_the_Pipeline_when_its_Job_ends()
    {
        var rig = new Rig();
        var (pipeline, socket) = await rig.Open();
        var stream = new BlockingDisposeStream();
        var (job, _) = await UploadInFlight(pipeline, socket, stream);

        job.Cancel();
        await socket.SentOfType("stopSource");
        socket.Say(new { type = "end", id = job.Id, reason = "stopped" });

        await AssertPipelineAnswersWhileDisposeBlocks(pipeline, stream);
    }

    [Fact]
    public async Task CloseAsync_waits_for_a_stream_whose_Dispose_blocks()
    {
        var rig = new Rig();
        var (pipeline, socket) = await rig.Open();
        var stream = new BlockingDisposeStream();
        await UploadInFlight(pipeline, socket, stream);

        var close = pipeline.CloseAsync();
        try
        {
            Assert.True(stream.Entered.Wait(TimeSpan.FromSeconds(5)));
            // Close finishing is not an event the Pipeline reports, so a Close that wrongly does not wait can only be waited for.
            await Eventually.Settle();
            Assert.False(close.IsCompleted);
        }
        finally
        {
            stream.Release.Set();
        }

        await close.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task A_stream_whose_Dispose_throws_fails_neither_the_Pipeline_nor_CloseAsync()
    {
        var rig = new Rig();
        var (pipeline, socket) = await rig.Open();
        var job = pipeline.SetSource(Chunked(() => new ThrowingDisposeStream()));
        _ = job.Messages().GetAsyncEnumerator().MoveNextAsync();
        await socket.SentOfType("setSource");
        socket.Say(new { type = "send", id = job.Id, credit = 100 });
        await Eventually.True(() => socket.Sent.OfType<BinaryFrame>().Any());

        await pipeline.CloseAsync().WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(PipelineState.Closed, pipeline.Status().State);
        Assert.Null(pipeline.Status().LastError);
    }

    [Fact]
    public async Task A_stream_whose_Dispose_blocks_does_not_stall_the_Pipeline_when_its_socket_is_replaced()
    {
        var rig = new Rig();
        var (pipeline, socket) = await rig.Open();
        var stream = new BlockingDisposeStream();
        await UploadInFlight(pipeline, socket, stream);

        socket.Close(1001, "going away");

        await AssertPipelineAnswersWhileDisposeBlocks(pipeline, stream);
    }

    [Fact]
    public async Task A_stream_whose_Dispose_blocks_does_not_stall_the_Pipeline_when_its_upload_ends()
    {
        var rig = new Rig();
        var (pipeline, socket) = await rig.Open();
        var stream = new BlockingDisposeStream();
        var job = pipeline.SetSource(Chunked(() => stream));
        _ = job.Messages().GetAsyncEnumerator().MoveNextAsync();
        await socket.SentOfType("setSource");
        // More credit than the stream holds: the read reaches the end of the stream, which ends the upload.
        socket.Say(new { type = "send", id = job.Id, credit = 20_000 });

        await AssertPipelineAnswersWhileDisposeBlocks(pipeline, stream);
    }

    [Fact]
    public async Task A_stream_that_fails_while_it_is_read_is_closed()
    {
        var rig = new Rig();
        var (pipeline, socket) = await rig.Open();
        var stream = new BrokenStream();
        var job = pipeline.SetSource(Chunked(() => stream));
        _ = job.Messages().GetAsyncEnumerator().MoveNextAsync();
        await socket.SentOfType("setSource");

        socket.Say(new { type = "send", id = job.Id, credit = 100 });
        await socket.SentOfType("stopSource");

        await Eventually.True(() => stream.Closed);
    }

    [Fact]
    public async Task A_stream_that_fails_after_its_socket_was_replaced_is_closed_once()
    {
        var rig = new Rig();
        var (pipeline, first) = await rig.Open();
        var stream = new CountedStream();
        var job = pipeline.SetSource(Chunked(() => stream));
        var next = job.Messages().GetAsyncEnumerator().MoveNextAsync().AsTask();
        await first.SentOfType("setSource");
        first.Say(new { type = "send", id = job.Id, credit = 100 });
        await Eventually.True(() => stream.Reading);
        first.Close(1001, "going away");
        Assert.True(await next);
        await Eventually.True(() => stream.Disposals == 1);

        var running = pipeline.BackgroundTasks;
        stream.Gate.Set();
        await Eventually.True(() => pipeline.BackgroundTasks < running);

        Assert.Equal(1, stream.Disposals);
    }
}
