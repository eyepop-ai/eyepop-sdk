using EyePop.Core;
using EyePop.Protocol;
using Xunit;
using static EyePop.Tests.Rig;
using static EyePop.Tests.Frames;
using static EyePop.Tests.PipelineTestReading;

namespace EyePop.Tests;

public class UploadStreamDisposalTests
{
    [Theory]
    [InlineData("its Run ends")]
    [InlineData("its socket is replaced")]
    [InlineData("the Pipeline closes")]
    public async Task The_stream_of_a_source_is_closed(string when)
    {
        var rig = new Rig();
        var (pipeline, socket) = await rig.Open();
        var stream = new TrackedStream(10_000);
        var run = pipeline.Run(Chunked(() => stream));
        var next = run.Messages().GetAsyncEnumerator().MoveNextAsync().AsTask();
        await socket.SentOfType("setSource");
        socket.Say(new { type = "send", id = run.Id, credit = 100 });
        await Eventually.True(() => socket.Sent.OfType<BinaryFrame>().Any());

        switch (when)
        {
            case "its Run ends":
                run.Cancel();
                await socket.SentOfType("stopSource");
                socket.Say(new { type = "end", id = run.Id, reason = "stopped" });
                await Eventually.True(() => stream.Closed);
                break;
            case "its socket is replaced":
                socket.Close(1001, "going away");
                await next;
                await Eventually.True(() => stream.Closed);
                break;
            case "the Pipeline closes":
                await pipeline.CloseAsync();
                // Close has waited for it, so no time may be needed.
                Assert.True(stream.Closed);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(when));
        }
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

    private static async Task<(Run, FakeSocket)> UploadInFlight(Pipeline pipeline, FakeSocket socket, BlockingDisposeStream stream)
    {
        var run = pipeline.Run(Chunked(() => stream));
        _ = run.Messages().GetAsyncEnumerator().MoveNextAsync();
        await socket.SentOfType("setSource");
        socket.Say(new { type = "send", id = run.Id, credit = 100 });
        await Eventually.True(() => socket.Sent.OfType<BinaryFrame>().Any());
        return (run, socket);
    }

    [Theory]
    [InlineData("its Run ends")]
    [InlineData("its socket is replaced")]
    [InlineData("its upload ends")]
    public async Task A_stream_whose_Dispose_blocks_does_not_stall_the_Pipeline(string when)
    {
        var rig = new Rig();
        var (pipeline, socket) = await rig.Open();
        var stream = new BlockingDisposeStream();
        var run = pipeline.Run(Chunked(() => stream));
        _ = run.Messages().GetAsyncEnumerator().MoveNextAsync();
        await socket.SentOfType("setSource");
        // Credit above what the stream holds makes the read reach the end of the stream, which ends the upload.
        socket.Say(new { type = "send", id = run.Id, credit = when == "its upload ends" ? 20_000 : 100 });
        if (when != "its upload ends") await Eventually.True(() => socket.Sent.OfType<BinaryFrame>().Any());

        if (when == "its Run ends")
        {
            run.Cancel();
            await socket.SentOfType("stopSource");
            socket.Say(new { type = "end", id = run.Id, reason = "stopped" });
        }
        else if (when == "its socket is replaced")
        {
            socket.Close(1001, "going away");
        }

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
        var run = pipeline.Run(Chunked(() => new ThrowingDisposeStream()));
        _ = run.Messages().GetAsyncEnumerator().MoveNextAsync();
        await socket.SentOfType("setSource");
        socket.Say(new { type = "send", id = run.Id, credit = 100 });
        await Eventually.True(() => socket.Sent.OfType<BinaryFrame>().Any());

        await pipeline.CloseAsync().WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(PipelineState.Closed, pipeline.Status().State);
        Assert.Null(pipeline.Status().LastError);
    }

    [Fact]
    public async Task A_stream_that_fails_while_it_is_read_is_closed()
    {
        var rig = new Rig();
        var (pipeline, socket) = await rig.Open();
        var stream = new BrokenStream();
        var run = pipeline.Run(Chunked(() => stream));
        _ = run.Messages().GetAsyncEnumerator().MoveNextAsync();
        await socket.SentOfType("setSource");

        socket.Say(new { type = "send", id = run.Id, credit = 100 });
        await socket.SentOfType("stopSource");

        await Eventually.True(() => stream.Closed);
    }

    [Fact]
    public async Task A_stream_that_fails_after_its_socket_was_replaced_is_closed_once()
    {
        var rig = new Rig();
        var (pipeline, first) = await rig.Open();
        var stream = new CountedStream();
        var run = pipeline.Run(Chunked(() => stream));
        var next = run.Messages().GetAsyncEnumerator().MoveNextAsync().AsTask();
        await first.SentOfType("setSource");
        first.Say(new { type = "send", id = run.Id, credit = 100 });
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
