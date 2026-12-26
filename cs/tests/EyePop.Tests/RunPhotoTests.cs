using System.Net;
using Xunit;

namespace EyePop.Tests;

public class RunPhotoTests
{
    private readonly FakeEyePop eyePop = new();

    private static CancellationToken TestCancellation => TestContext.Current.CancellationToken;

    private static HttpResponseMessage Overloaded(int retryAfterSeconds)
    {
        var answer = FakeEyePop.Json("{}", HttpStatusCode.ServiceUnavailable);
        answer.Headers.RetryAfter = new(TimeSpan.FromSeconds(retryAfterSeconds));
        return answer;
    }

    [Fact]
    public async Task A_photo_is_one_multipart_request_of_its_options_the_pop_and_the_image()
    {
        var photo = Photo.FromBytes("pixels"u8.ToArray()) with { Fps = "1/2" };

        var result = await eyePop.Client().RunAsync("eyepop.person", photo, cancellationToken: TestCancellation);

        var sent = Assert.Single(eyePop.Photos);
        Assert.Equal("/api/v1/pipeline", sent.Url.AbsolutePath);
        Assert.Equal(["request application/json", "image image/*"], sent.Parts);
        Assert.Contains("""{"fps":"1/2","pop":{"components":[{"type":"inference","ability":"eyepop.person:latest"}]}}""", sent.Body);
        Assert.Contains("pixels", sent.Body);
        Assert.Same(photo, result.Source);
        Assert.Equal(1.5, result.ComputeUnits);
    }

    [Fact]
    public async Task A_temporary_failure_is_retried_no_sooner_than_retry_after_and_reported()
    {
        eyePop.AnswerPhoto = (_, _) => Task.FromResult(eyePop.Photos.Count == 1 ? Overloaded(20) : FakeEyePop.Predictions());
        var statuses = new List<Status>();
        var stream = new MemoryStream("pixels"u8.ToArray());

        var run = eyePop.Client().RunAsync("eyepop.person", stream, new Reports(statuses), TestCancellation);
        eyePop.Time.Advance(TimeSpan.FromSeconds(19));
        Assert.Single(eyePop.Photos);
        eyePop.Time.Advance(TimeSpan.FromSeconds(1));
        var result = await run;

        var status = Assert.Single(statuses);
        Assert.Equal(
            (StatusState.Retrying, ErrorCode.Overloaded, TimeSpan.FromSeconds(20)),
            (status.State, status.Error!.Code, status.RetryIn));
        Assert.Contains("pixels", eyePop.Photos[1].Body);
        Assert.Same(stream, result.Source);
    }

    [Fact]
    public async Task A_refusal_of_the_request_is_not_retried()
    {
        eyePop.AnswerPhoto = (_, _) => Task.FromResult(FakeEyePop.Json("""{"error":"invalid_pop"}""", HttpStatusCode.BadRequest));
        var statuses = new List<Status>();

        var failure = await Assert.ThrowsAsync<EyePopException>(
            () => eyePop.Client().RunAsync("eyepop.person", [1], new Reports(statuses), TestCancellation));

        Assert.Equal(ErrorCode.InvalidPop, failure.Code);
        Assert.Empty(statuses);
    }

    [Fact]
    public async Task The_last_error_is_given_when_the_next_wait_would_pass_the_deadline()
    {
        eyePop.AnswerPhoto = (_, _) => Task.FromResult(Overloaded(11));
        var client = eyePop.Client(new EyePopOptions { Timeout = TimeSpan.FromSeconds(10) });

        var failure = await Assert.ThrowsAsync<EyePopException>(
            () => client.RunAsync("eyepop.person", [1], cancellationToken: TestCancellation));

        Assert.Equal(ErrorCode.Overloaded, failure.Code);
        Assert.Single(eyePop.Photos);
    }

    [Fact]
    public async Task A_try_without_an_answer_times_out()
    {
        eyePop.AnswerPhoto = async (_, cancellationToken) =>
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return FakeEyePop.Predictions();
        };
        var client = eyePop.Client(new EyePopOptions { Timeout = TimeSpan.FromSeconds(10) });

        var run = client.RunAsync("eyepop.person", [1], cancellationToken: TestCancellation);
        eyePop.Time.Advance(TimeSpan.FromSeconds(10));
        var failure = await Assert.ThrowsAsync<EyePopException>(() => run);

        Assert.Equal(ErrorCode.TimedOut, failure.Code);
        Assert.IsAssignableFrom<OperationCanceledException>(failure.InnerException);
    }

    [Fact]
    public async Task Cancelling_during_a_wait_throws_operation_canceled()
    {
        eyePop.AnswerPhoto = (_, _) => Task.FromResult(Overloaded(20));
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestCancellation);

        var run = eyePop.Client().RunAsync("eyepop.person", [1], cancellationToken: cancellation.Token);
        await cancellation.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);
    }

    [Fact]
    public async Task A_file_that_cannot_be_read_throws_file_unreadable_and_sends_nothing()
    {
        var missing = Photo.FromFile(Path.Combine(AppContext.BaseDirectory, "missing.jpg"));

        var failure = await Assert.ThrowsAsync<EyePopException>(
            () => eyePop.Client().RunAsync("eyepop.person", missing, cancellationToken: TestCancellation));

        Assert.Equal(ErrorCode.FileUnreadable, failure.Code);
        Assert.Empty(eyePop.Exchanges);
    }

    private sealed class Reports(List<Status> statuses) : IProgress<Status>
    {
        public void Report(Status value) => statuses.Add(value);
    }
}
