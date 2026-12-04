using EyePop.Core;
using EyePop.Protocol;
using Xunit;
using static EyePop.Tests.Rig;
using static EyePop.Tests.Frames;
using static EyePop.Tests.PipelineTestReading;

namespace EyePop.Tests;

/// <summary>The frames an upload goes out in over a socket.</summary>
public class PipelineUploadTests
{
    [Fact]
    public async Task An_upload_stream_of_known_length_within_8_MiB_goes_as_one_combined_frame()
    {
        var rig = new Rig();
        var (pipeline, socket) = await rig.Open();
        var content = UploadContent.FromStream(() => new MemoryStream(new byte[] { 1, 2, 3, 4 }), 4);

        pipeline.SetSource(new Source(new Media.Upload("image/jpeg", content)));

        await Eventually.True(() => socket.Sent.OfType<BinaryFrame>().Any());
        var frame = socket.Sent.OfType<BinaryFrame>().Single();
        Assert.Equal(0x02, frame.Bytes.Span[0]);
        Assert.Equal(new byte[] { 1, 2, 3, 4 }, frame.Bytes.Span[^4..].ToArray());
    }

    private static async Task<(Job, FakeSocket)> ChunkedUploadWithHeaderSent()
    {
        var rig = new Rig();
        var (pipeline, socket) = await rig.Open();
        var content = UploadContent.FromStream(() => new MemoryStream(new byte[100_000]));
        var job = pipeline.SetSource(new Source(new Media.Upload("video/mp4", content)));
        _ = job.Messages().GetAsyncEnumerator().MoveNextAsync().AsTask();
        await socket.SentOfType("setSource");
        return (job, socket);
    }

    [Fact]
    public async Task A_chunked_upload_sends_no_bytes_before_credit()
    {
        var (_, socket) = await ChunkedUploadWithHeaderSent();

        Assert.Empty(socket.Sent.OfType<BinaryFrame>());
    }

    [Fact]
    public async Task A_chunked_upload_sends_at_most_64_KiB_per_frame_under_credit()
    {
        var (job, socket) = await ChunkedUploadWithHeaderSent();
        socket.Say(new { type = "send", id = job.Id, credit = 70_000 });
        await Eventually.True(() => socket.Sent.OfType<BinaryFrame>().Count() == 2);
        socket.Say(new { type = "credit", id = job.Id, bytes = 40_000 });
        await socket.SentOfType("uploaded");

        var sizes = socket.Sent.OfType<BinaryFrame>().Select(f => f.Bytes.Length - 1).ToArray();

        Assert.Equal(new[] { 65_536, 4_464, 30_000 }, sizes);
        Assert.All(socket.Sent.OfType<BinaryFrame>(), f => Assert.Equal(0x01, f.Bytes.Span[0]));
    }

    [Fact]
    public async Task A_chunked_upload_sends_uploaded_for_its_Job_after_the_last_chunk()
    {
        var (job, socket) = await ChunkedUploadWithHeaderSent();
        socket.Say(new { type = "send", id = job.Id, credit = 200_000 });

        var uploaded = await socket.SentOfType("uploaded");

        Assert.Equal(job.Id, Rig.Id(uploaded));
        Assert.Equal("uploaded", Type(socket.SentJson.Last()));
    }
}
