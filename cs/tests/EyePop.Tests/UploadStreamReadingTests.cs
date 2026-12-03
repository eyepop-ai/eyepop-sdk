using EyePop.Core;
using EyePop.Protocol;
using Xunit;
using static EyePop.Tests.Rig;
using static EyePop.Tests.Frames;
using static EyePop.Tests.PipelineTestReading;

namespace EyePop.Tests;

/// <summary>How the Pipeline opens and reads the caller's stream.</summary>
public class UploadStreamReadingTests
{
    [Fact]
    public async Task The_callers_stream_is_opened_outside_the_Pipelines_lock()
    {
        var rig = new Rig();
        var (pipeline, socket) = await rig.Open();
        bool? free = null;
        var content = UploadContent.FromStream(() =>
        {
            // Sending a command steps the core under the lock: from another thread it returns only if this thread does not hold it.
            free = Task.Run(() => { _ = pipeline.PingAsync(); }).Wait(TimeSpan.FromSeconds(2));
            return new MemoryStream(new byte[10]);
        }, 10);

        pipeline.SetSource(new Source(new Media.Upload("image/jpeg", content)));
        await Eventually.True(() => free is not null);

        Assert.True(free);
    }

    [Fact]
    public async Task Close_cancels_a_read_of_the_callers_stream_that_is_waiting()
    {
        var rig = new Rig();
        var (pipeline, socket) = await rig.Open();
        var stream = new HangingStream();
        var job = pipeline.SetSource(Chunked(() => stream));
        _ = job.Messages().GetAsyncEnumerator().MoveNextAsync();
        await socket.SentOfType("setSource");
        socket.Say(new { type = "send", id = job.Id, credit = 100 });
        await Eventually.True(() => stream.Reading);

        await pipeline.CloseAsync().WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(PipelineState.Closed, pipeline.Status().State);
    }

    [Fact]
    public async Task Two_uploads_started_together_are_each_sent()
    {
        var rig = new Rig();
        var (pipeline, socket) = await rig.Open();
        Source Upload(byte marker) =>
            new(new Media.Upload("image/jpeg", UploadContent.FromStream(() => new MemoryStream(new[] { marker }), 1)));

        pipeline.SetSource(Upload(7));
        pipeline.SetSource(Upload(8));

        await Eventually.True(() => socket.Sent.OfType<BinaryFrame>().Count() == 2);
        var markers = socket.Sent.OfType<BinaryFrame>().Select(f => f.Bytes.Span[^1]).Order();
        Assert.Equal(new byte[] { 7, 8 }, markers);
    }
}
