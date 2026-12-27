using System.Buffers.Text;
using System.Net;
using System.Text;
using Xunit;

namespace EyePop.Tests;

public class TokenTests
{
    private readonly FakeEyePop eyePop = new();

    private static CancellationToken TestCancellation => TestContext.Current.CancellationToken;

    private Task<Result> RunPhotoAsync(EyePopClient client) =>
        client.RunAsync("eyepop.person:latest", [1, 2, 3], cancellationToken: TestCancellation);

    [Fact]
    public async Task Concurrent_runs_share_one_exchange()
    {
        var exchangeAnswer = new TaskCompletionSource<HttpResponseMessage>();
        eyePop.AnswerExchange = _ => exchangeAnswer.Task;
        var client = eyePop.Client();

        var first = RunPhotoAsync(client);
        var second = RunPhotoAsync(client);
        exchangeAnswer.SetResult(FakeEyePop.Token("shared"));
        await Task.WhenAll(first, second);

        Assert.Single(eyePop.Exchanges);
        Assert.Equal(["shared", "shared"], eyePop.Photos.Select(photo => photo.Bearer));
    }

    [Fact]
    public async Task A_token_is_renewed_60_seconds_before_it_expires()
    {
        var client = eyePop.Client();

        await RunPhotoAsync(client);
        eyePop.Time.Advance(TimeSpan.FromSeconds(3539));
        await RunPhotoAsync(client);
        eyePop.Time.Advance(TimeSpan.FromSeconds(1));
        await RunPhotoAsync(client);

        Assert.Equal(["token-1", "token-1", "token-2"], eyePop.Photos.Select(photo => photo.Bearer));
    }

    [Fact]
    public async Task A_refused_token_is_renewed_once_and_the_photo_sent_again()
    {
        eyePop.AnswerPhoto = (photo, _) => Task.FromResult(
            photo.Bearer == "token-1" ? FakeEyePop.Json("{}", HttpStatusCode.Unauthorized) : FakeEyePop.Predictions());

        await RunPhotoAsync(eyePop.Client());

        Assert.Equal(["token-1", "token-2"], eyePop.Photos.Select(photo => photo.Bearer));
    }

    [Fact]
    public async Task A_refused_token_that_the_exchange_gives_again_is_not_sent_again()
    {
        eyePop.AnswerExchange = _ => Task.FromResult(FakeEyePop.Token("same"));
        eyePop.AnswerPhoto = (_, _) => Task.FromResult(FakeEyePop.Json("{}", HttpStatusCode.Unauthorized));

        var failure = await Assert.ThrowsAsync<EyePopException>(() => RunPhotoAsync(eyePop.Client()));

        Assert.Equal(ErrorCode.Unauthorized, failure.Code);
        Assert.Single(eyePop.Photos);
    }

    [Fact]
    public async Task A_renewed_token_that_is_refused_too_is_not_sent_by_the_next_run()
    {
        eyePop.AnswerPhoto = (photo, _) => Task.FromResult(
            photo.Bearer == "token-3" ? FakeEyePop.Predictions() : FakeEyePop.Json("{}", HttpStatusCode.Unauthorized));
        var client = eyePop.Client();

        await Assert.ThrowsAsync<EyePopException>(() => RunPhotoAsync(client));
        await RunPhotoAsync(client);

        Assert.Equal(["token-1", "token-2", "token-3"], eyePop.Photos.Select(photo => photo.Bearer));
    }

    [Fact]
    public async Task A_401_whose_body_cannot_be_read_still_renews_the_token()
    {
        eyePop.AnswerPhoto = (photo, _) => Task.FromResult(photo.Bearer == "token-1"
            ? new HttpResponseMessage(HttpStatusCode.Unauthorized) { Content = new UnreadableContent() }
            : FakeEyePop.Predictions());

        await eyePop.PassTimeUntilDoneAsync(RunPhotoAsync(eyePop.Client()));

        Assert.Equal(["token-1", "token-2"], eyePop.Photos.Select(photo => photo.Bearer));
    }

    [Fact]
    public async Task A_late_refusal_of_an_older_token_does_not_bring_back_a_newer_refused_one()
    {
        var lateAnswer = new TaskCompletionSource<HttpResponseMessage>();
        var refusal = () => FakeEyePop.Json("{}", HttpStatusCode.Unauthorized);
        eyePop.AnswerExchange = _ => Task.FromResult(FakeEyePop.Token(eyePop.Exchanges.Count == 1 ? "older" : "newer"));
        eyePop.AnswerPhoto = (_, _) => eyePop.Photos.Count switch
        {
            1 => lateAnswer.Task,
            3 => Task.FromResult(FakeEyePop.Predictions()),
            _ => Task.FromResult(refusal()),
        };
        var client = eyePop.Client();

        var lateRun = RunPhotoAsync(client);
        await RunPhotoAsync(client);
        await Assert.ThrowsAsync<EyePopException>(() => RunPhotoAsync(client));
        lateAnswer.SetResult(refusal());
        var failure = await Assert.ThrowsAsync<EyePopException>(() => lateRun);

        Assert.Equal(ErrorCode.Unauthorized, failure.Code);
        Assert.Equal(["older", "older", "newer", "newer"], eyePop.Photos.Select(photo => photo.Bearer));
    }

    [Fact]
    public async Task A_jwt_that_names_an_account_is_sent_without_an_exchange()
    {
        var claims = Base64Url.EncodeToString(Encoding.UTF8.GetBytes("""{"https://ident.eyepop.ai/account-uuid":"account"}"""));
        var jwt = $"header.{claims}.signature";

        await RunPhotoAsync(eyePop.Client(new EyePopOptions { Jwt = jwt }));

        Assert.Empty(eyePop.Exchanges);
        Assert.Equal(jwt, Assert.Single(eyePop.Photos).Bearer);
    }

    [Fact]
    public async Task A_failed_exchange_is_retried_and_not_kept()
    {
        eyePop.AnswerExchange = _ => throw new HttpRequestException();
        var client = eyePop.Client();

        var reports = new Reports();

        var run = client.RunAsync("eyepop.person:latest", [1], reports, TestCancellation);
        await reports.FirstStatus.WaitAsync(TestCancellation);
        eyePop.AnswerExchange = null;
        await eyePop.PassTimeUntilDoneAsync(run);

        Assert.Equal(2, eyePop.Exchanges.Count);
    }

    private sealed class UnreadableContent : HttpContent
    {
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) => throw new IOException();

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }
    }
}
