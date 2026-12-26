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
        client.RunAsync("eyepop.person", [1, 2, 3], cancellationToken: TestCancellation);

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

        var run = RunPhotoAsync(client);
        eyePop.AnswerExchange = null;
        eyePop.Time.Advance(TimeSpan.FromSeconds(1));
        await run;

        Assert.Equal(2, eyePop.Exchanges.Count);
    }
}
