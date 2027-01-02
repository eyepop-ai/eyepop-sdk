using System.IO.Pipelines;
using System.Net;
using Xunit;

namespace EyePop.Tests;

public class RecordingTests
{
    private readonly FakeEyePop eyePop = new();

    private static CancellationToken TestCancellation => TestContext.Current.CancellationToken;

    private Recording Recording => eyePop.Client().Recording("v1.abc");

    private static HttpResponseMessage Range() => FakeEyePop.Json("""{"start_ns":0,"end_ns":5}""");

    private static HttpResponseMessage Refusal(int status, string reason)
    {
        var json = $$"""{"error":"media unavailable","reason":"{{reason}}","message":"in words"}""";
        return FakeEyePop.Json(json, (HttpStatusCode)status);
    }

    private static HttpResponseMessage Clip(HttpContent video, string start, string end)
    {
        var answer = new HttpResponseMessage { Content = video };
        answer.Headers.Add("X-Start-Ns", start);
        answer.Headers.Add("X-End-Ns", end);
        answer.Headers.Add("X-Milli-Compute-Units", "1500");
        return answer;
    }

    [Fact]
    public async Task A_frame_is_one_request_with_the_token_for_its_moment_and_the_whole_pixels_around_its_box()
    {
        byte[] jpeg = [1, 2];
        eyePop.AnswerRead = () =>
        {
            var answer = new HttpResponseMessage { Content = new ByteArrayContent(jpeg) };
            answer.Headers.Add("X-Milli-Compute-Units", "3");
            return answer;
        };
        var person = new PredictedObject { X = 20.8, Y = 226.9, Width = 215.7, Height = 631.9 };
        var options = new FrameOptions { Box = FrameBox.Around(person), MaxWidth = 640 };

        var frame = await Recording.FrameAsync(1_500_000_000, options, TestCancellation);

        var sent = Assert.Single(eyePop.Reads);
        Assert.Equal("/api/v1/media/v1.abc/frame?timestamp=1500000000&bbox=20,226,217,633&maxWidth=640", sent.Url.PathAndQuery);
        Assert.Equal("token-1", sent.Bearer);
        Assert.Equal(jpeg, frame.Image);
        Assert.Equal(0.003, frame.ComputeUnits);
    }

    [Fact]
    public void An_object_without_a_size_has_no_box()
    {
        var point = new PredictedObject { X = 1, Y = 2 };

        var failure = Assert.Throws<EyePopException>(() => FrameBox.Around(point));

        Assert.Equal(ErrorCode.InvalidRequest, failure.Code);
    }

    [Fact]
    public async Task A_clip_has_its_real_bounds_and_streams_for_longer_than_a_try_may_take()
    {
        var video = new Pipe();
        var content = new StreamContent(video.Reader.AsStream());
        eyePop.AnswerRead = () => Clip(content, "90", "210");

        using var clip = await Recording.ClipAsync(100, 200, TestCancellation);
        eyePop.Time.Advance(TimeSpan.FromMinutes(20));
        await video.Writer.WriteAsync(new byte[] { 1, 2 }, TestCancellation);
        await video.Writer.CompleteAsync();
        using var received = new MemoryStream();
        await clip.Video.CopyToAsync(received, TestCancellation);

        Assert.Equal("?start=100&end=200", Assert.Single(eyePop.Reads).Url.Query);
        Assert.Equal((90, 210, 1.5), (clip.Start, clip.End, clip.ComputeUnits));
        Assert.Equal([1, 2], received.ToArray());
    }

    [Fact]
    public async Task Range_gives_the_moments_EyePop_holds()
    {
        eyePop.AnswerRead = Range;

        Assert.Equal(new RecordingRange(0, 5), await Recording.RangeAsync(TestCancellation));
    }

    [Fact]
    public async Task DatasetStatus_reads_what_EyePop_sends_for_a_running_recording()
    {
        eyePop.AnswerRead = () => FakeEyePop.Json("""
            {"mediaId":"v1.abc","datasetUuid":"uuid","annotate":true,"popName":"pop","credential":"caller",
             "startedAt":"2027-01-01T00:00:00Z","endedAt":null,"lastSeenAt":"2027-01-01T00:05:00Z","coveredNs":null,
             "lostFlushes":0,"chunks":{"pending":1,"done":2,"dropped":0},"drops":{"media_expired":3},"assets":2,"bytesUploaded":9}
            """);

        var status = await Recording.DatasetStatusAsync(TestCancellation);

        Assert.EndsWith("/v1.abc/dataset", Assert.Single(eyePop.Reads).Url.AbsolutePath);
        Assert.Equal((2L, 3L, null), (status.Chunks.Done, status.Drops["media_expired"], status.EndedAt));
    }

    [Fact]
    public async Task An_answer_without_a_range_is_unexpected()
    {
        var failure = await Assert.ThrowsAsync<EyePopException>(() => Recording.RangeAsync(TestCancellation));

        Assert.Equal(ErrorCode.UnexpectedAnswer, failure.Code);
    }

    [Theory]
    [InlineData("", "5")]
    [InlineData("0", "later")]
    public async Task A_clip_whose_bounds_are_not_numbers_is_unexpected(string start, string end)
    {
        eyePop.AnswerRead = () => Clip(new ByteArrayContent([1]), start, end);

        var failure = await Assert.ThrowsAsync<EyePopException>(() => Recording.ClipAsync(0, 5, TestCancellation));

        Assert.Equal(ErrorCode.UnexpectedAnswer, failure.Code);
    }

    [Fact]
    public async Task The_code_of_a_refusal_is_its_reason_and_the_read_is_not_tried_again()
    {
        eyePop.AnswerRead = () => Refusal(410, "media_expired");

        var failure = await Assert.ThrowsAsync<EyePopException>(
            () => Recording.FrameAsync(0, cancellationToken: TestCancellation));

        Assert.Equal(ErrorCode.MediaExpired, failure.Code);
        Assert.Single(eyePop.Reads);
    }

    [Fact]
    public async Task A_read_that_fails_at_EyePop_is_tried_again()
    {
        eyePop.AnswerRead = () => eyePop.Reads.Count == 1 ? Refusal(502, "media_cache_unreachable") : Range();

        await eyePop.PassTimeUntilDoneAsync(Recording.RangeAsync(TestCancellation));

        Assert.Equal(2, eyePop.Reads.Count);
    }

    [Fact]
    public async Task A_moment_that_is_not_recorded_yet_is_tried_again_for_30_seconds()
    {
        eyePop.AnswerRead = () =>
        {
            var answer = Refusal(425, "media_not_yet_available");
            answer.Headers.RetryAfter = new(TimeSpan.FromSeconds(10));
            return answer;
        };

        var read = Recording.FrameAsync(0, cancellationToken: TestCancellation);
        for (var waits = 0; waits < 3; waits++)
        {
            Assert.False(read.IsCompleted);
            eyePop.Time.Advance(TimeSpan.FromSeconds(10));
        }
        var failure = await Assert.ThrowsAsync<EyePopException>(() => read.WaitAsync(TimeSpan.FromSeconds(5), TestCancellation));

        Assert.Equal(ErrorCode.MediaNotYetAvailable, failure.Code);
        Assert.Equal(4, eyePop.Reads.Count);
    }

    [Fact]
    public async Task A_missing_API_key_fails_the_read_and_not_Recording()
    {
        var dependencies = eyePop.Dependencies() with { ReadEnvironment = _ => null };
        var recording = new EyePopClient(null, dependencies).Recording("v1.abc");

        var failure = await Assert.ThrowsAsync<EyePopException>(() => recording.RangeAsync(TestCancellation));

        Assert.Equal(ErrorCode.MissingApiKey, failure.Code);
    }
}
