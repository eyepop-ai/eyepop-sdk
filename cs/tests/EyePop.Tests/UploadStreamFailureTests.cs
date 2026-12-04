using EyePop.Core;
using EyePop.Protocol;
using Xunit;
using static EyePop.Tests.Rig;
using static EyePop.Tests.Frames;
using static EyePop.Tests.PipelineTestReading;

namespace EyePop.Tests;

/// <summary>A stream that fails to open or to read ends its Job with that failure, however the server ends the Job.</summary>
public class UploadStreamFailureTests
{
    [Theory]
    [InlineData("http")]
    [InlineData("cancelled")]
    [InlineData("io")]
    public async Task A_stream_that_fails_to_open_ends_the_Job_at_once_with_that_failure_and_sends_nothing_for_it(string kind)
    {
        var rig = new Rig();
        var (pipeline, socket) = await rig.Open();
        Exception failure = kind switch
        {
            "http" => new HttpRequestException("download failed"),
            "cancelled" => new TaskCanceledException("the caller's own timeout"),
            _ => new IOException("disk gone"),
        };
        var content = UploadContent.FromStream(() => throw failure, 10);

        var job = pipeline.SetSource(new Source(new Media.Upload("image/jpeg", content)));

        var error = await Assert.ThrowsAnyAsync<Exception>(async () => { await foreach (var _ in job.Messages()) { } });
        Assert.Same(failure, error);
        Assert.DoesNotContain(socket.SentJson, j => Type(j) is "setSource" or "stopSource");
    }

    [Theory]
    [InlineData("messages", "stopped")]
    [InlineData("messages", "error")]
    [InlineData("predictions", "stopped")]
    [InlineData("predictions", "error")]
    public async Task A_Job_whose_stream_failed_completes_with_that_exception_through_either_view_whatever_the_server_ends_with(string view, string reason)
    {
        var rig = new Rig();
        var (pipeline, socket) = await rig.Open();
        var stream = new BrokenStream();
        var job = pipeline.SetSource(Chunked(() => stream));
        var read = Drain(job, view);
        await socket.SentOfType("setSource");

        socket.Say(new { type = "send", id = job.Id, credit = 100 });
        await socket.SentOfType("stopSource");
        socket.Say(new { type = "end", id = job.Id, reason });

        var error = await Assert.ThrowsAsync<IOException>(() => read);
        Assert.Equal("read failed", error.Message);
        await Eventually.True(() => stream.Closed);
    }

    [Theory]
    [InlineData("messages")]
    [InlineData("predictions")]
    public async Task A_cancelled_Job_completes_without_an_error_through_either_view_even_when_the_server_ends_it_with_error(string view)
    {
        var rig = new Rig();
        var (pipeline, socket) = await rig.Open();
        var job = pipeline.SetSource(Chunked(() => new TrackedStream(10)));
        var read = Drain(job, view);
        await socket.SentOfType("setSource");

        job.Cancel();
        await socket.SentOfType("stopSource");
        socket.Say(new { type = "end", id = job.Id, reason = "error" });

        await read;
        Assert.True(read.IsCompletedSuccessfully);
    }

    private static Task Drain(Job job, string view) => view == "messages"
        ? Task.Run(async () => { await foreach (var _ in job.Messages()) { } })
        : Task.Run(async () => { await foreach (var _ in job.Predictions()) { } });
}
