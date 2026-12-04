using EyePop.Core;
using EyePop.Protocol;
using Xunit;
using static EyePop.Tests.Rig;
using static EyePop.Tests.Frames;
using static EyePop.Tests.PipelineTestReading;

namespace EyePop.Tests;

/// <summary>An upload in flight when its socket is replaced restarts on the new socket, and the old socket's late reads cannot disturb it.</summary>
public class UploadAfterReconnectTests
{
    [Fact]
    public async Task A_read_that_outlives_its_socket_does_not_cost_the_new_socket_a_second_open_of_the_stream()
    {
        var rig = new Rig();
        var (pipeline, first) = await rig.Open();
        using var gate = new ManualResetEventSlim();
        var opens = 0;
        // The first stream is short, so its late read ends the upload: that is the read that must not evict the new socket's reader.
        var job = pipeline.SetSource(Chunked(() =>
        {
            if (Interlocked.Increment(ref opens) == 1)
            {
                gate.Wait();
                return new MemoryStream(new byte[100]);
            }
            return new MemoryStream(new byte[100_000]);
        }));
        var messages = job.Messages().GetAsyncEnumerator();
        var next = messages.MoveNextAsync().AsTask();
        await first.SentOfType("setSource");
        first.Say(new { type = "send", id = job.Id, credit = 70_000 });
        await Eventually.True(() => opens == 1);

        first.Close(1001, "going away");
        Assert.True(await next);
        await rig.AdvanceUntilConnect();
        var second = await rig.Sockets.Socket(1);
        await Rig.Answer(second, "setPop");
        await second.SentOfType("setSource");
        second.Say(new { type = "send", id = job.Id, credit = 70_000 });
        await Eventually.True(() => second.Sent.OfType<BinaryFrame>().Count() == 2);
        gate.Set();
        second.Say(new { type = "credit", id = job.Id, bytes = 40_000 });
        await second.SentOfType("uploaded");

        Assert.Equal(2, opens);
        Assert.Equal(new[] { 65_536, 4_464, 30_000 }, second.Sent.OfType<BinaryFrame>().Select(f => f.Bytes.Length - 1).ToArray());
        Assert.Empty(first.Sent.OfType<BinaryFrame>());
    }

    [Fact]
    public async Task A_reconnect_sends_an_upload_again_from_its_first_byte_by_opening_the_stream_again()
    {
        var rig = new Rig();
        var (pipeline, first) = await rig.Open();
        var opens = 0;
        var job = pipeline.SetSource(Chunked(() =>
        {
            Interlocked.Increment(ref opens);
            return new MemoryStream(Enumerable.Range(0, 1000).Select(i => (byte)i).ToArray());
        }));
        var messages = job.Messages().GetAsyncEnumerator();
        var next = messages.MoveNextAsync().AsTask();
        await first.SentOfType("setSource");
        first.Say(new { type = "send", id = job.Id, credit = 400 });
        await Eventually.True(() => first.Sent.OfType<BinaryFrame>().Any());

        first.Close(1001, "going away");
        Assert.True(await next);
        await rig.AdvanceUntilConnect();
        var second = await rig.Sockets.Socket(1);
        await Rig.Answer(second, "setPop");
        await second.SentOfType("setSource");
        second.Say(new { type = "send", id = job.Id, credit = 2000 });
        await second.SentOfType("uploaded");

        Assert.Equal(2, opens);
        var resent = second.Sent.OfType<BinaryFrame>().Single().Bytes.Span[1..].ToArray();
        Assert.Equal(1000, resent.Length);
        Assert.Equal(0, resent[0]);
    }

    [Fact]
    public async Task A_stream_failing_after_its_socket_was_replaced_does_not_stop_the_source_on_the_new_socket()
    {
        var rig = new Rig();
        var (pipeline, first) = await rig.Open();
        using var gate = new ManualResetEventSlim();
        var opens = 0;
        var job = pipeline.SetSource(Chunked(() =>
        {
            if (Interlocked.Increment(ref opens) == 1)
            {
                gate.Wait();
                throw new IOException("old read failed late");
            }
            return new MemoryStream(new byte[10]);
        }));
        var messages = job.Messages().GetAsyncEnumerator();
        var next = messages.MoveNextAsync().AsTask();
        await first.SentOfType("setSource");
        first.Say(new { type = "send", id = job.Id, credit = 100 });
        await Eventually.True(() => opens == 1);
        first.Close(1001, "going away");
        Assert.True(await next);
        await rig.AdvanceUntilConnect();
        var second = await rig.Sockets.Socket(1);
        await Rig.Answer(second, "setPop");
        await second.SentOfType("setSource");

        var running = pipeline.BackgroundTasks;
        gate.Set();
        await Eventually.True(() => pipeline.BackgroundTasks < running);
        await Flushed(pipeline, second);

        Assert.DoesNotContain(second.SentJson, j => Type(j) == "stopSource");
        Assert.Equal(PipelineState.Open, pipeline.Status().State);
    }
}
