using System.Net;
using EyePop.Core;
using EyePop.Shell;
using Xunit;

namespace EyePop.Tests;

public class HttpExchangeTests
{
    private const string ApiKey = "sk-test-key-value";
    private static readonly Auth.Exchange Auth = new(new Uri("https://auth.example.com/base/"), ApiKey);

    private sealed class Stub(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public HttpRequestMessage? Seen { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Seen = request;
            return Task.FromResult(respond(request));
        }
    }

    private static HttpResponseMessage Json(HttpStatusCode status, string body) =>
        new(status) { Content = new StringContent(body) };

    private static (HttpExchange, Stub, FakeTime) Exchange(Func<HttpRequestMessage, HttpResponseMessage> respond, Guid? account = null)
    {
        var stub = new Stub(respond);
        var time = new FakeTime();
        return (new HttpExchange(Auth, account, time, new HttpClient(stub)), stub, time);
    }

    [Theory]
    [InlineData("1", 1)]
    [InlineData("2e11", 2e11)]
    public async Task The_smallest_and_a_very_large_expires_in_are_accepted(string expiresIn, double seconds)
    {
        var (exchange, _, time) = Exchange(_ => Json(HttpStatusCode.OK, $$"""{"access_token":"j","expires_in":{{expiresIn}}}"""));

        var token = Reported.Ok(await exchange.ExchangeAsync(default));

        Assert.Equal(time.GetUtcNow() + TimeSpan.FromSeconds(seconds), token.ExpiresAt);
    }

    private static async Task<(Token, HttpRequestMessage, FakeTime)> ExchangeOnce()
    {
        var (exchange, stub, time) = Exchange(_ => Json(HttpStatusCode.OK, """{"access_token":"the-jwt","expires_in":3600}"""));
        var token = Reported.Ok(await exchange.ExchangeAsync(default));
        return (token, stub.Seen!, time);
    }

    [Fact]
    public async Task Posts_to_the_authenticate_endpoint()
    {
        var (_, request, _) = await ExchangeOnce();

        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("https://auth.example.com/base/v1/auth/authenticate", request.RequestUri!.ToString());
    }

    [Fact]
    public async Task Sends_the_key_as_a_bearer_credential()
    {
        var (_, request, _) = await ExchangeOnce();

        Assert.Equal($"Bearer {ApiKey}", request.Headers.Authorization!.ToString());
    }

    [Fact]
    public async Task Returns_the_jwt_the_server_issued()
    {
        var (token, _, _) = await ExchangeOnce();

        Assert.Equal("the-jwt", token.Jwt);
    }

    [Fact]
    public async Task Returns_an_expiry_of_expires_in_seconds_from_now()
    {
        var (token, _, time) = await ExchangeOnce();

        Assert.Equal(time.GetUtcNow() + TimeSpan.FromHours(1), token.ExpiresAt);
    }

    [Fact]
    public async Task Sends_the_account_uuid_as_a_query_parameter_when_set()
    {
        var account = Guid.NewGuid();
        var (exchange, stub, _) = Exchange(_ => Json(HttpStatusCode.OK, """{"access_token":"j","expires_in":60}"""), account);

        await exchange.ExchangeAsync(default);

        Assert.Equal($"?account_uuid={account:N}", stub.Seen!.RequestUri!.Query);
    }

    [Fact]
    public async Task A_refusal_carries_the_status_and_never_the_key_or_the_body()
    {
        var (exchange, _, _) = Exchange(_ => Json(HttpStatusCode.Unauthorized, $"bad key {ApiKey}"));

        var failure = Reported.Failed<Token, Failure.Exchange>(await exchange.ExchangeAsync(default));

        Assert.Equal(401, failure.Status);
        Assert.DoesNotContain(ApiKey, failure.ToString());
    }

    [Fact]
    public async Task A_429_carries_its_Retry_After()
    {
        var (exchange, _, _) = Exchange(_ =>
        {
            var response = Json(HttpStatusCode.TooManyRequests, "");
            response.Headers.TryAddWithoutValidation("Retry-After", "7");
            return response;
        });

        var failure = Reported.Failed<Token, Failure.Exchange>(await exchange.ExchangeAsync(default));

        Assert.Equal(429, failure.Status);
        Assert.Equal(TimeSpan.FromSeconds(7), failure.RetryAfter);
    }

    [Fact]
    public async Task A_connection_failure_has_no_status()
    {
        var (exchange, _, _) = Exchange(_ => throw new HttpRequestException($"cannot reach auth.example.com with {ApiKey}"));

        var failure = Reported.Failed<Token, Failure.Exchange>(await exchange.ExchangeAsync(default));

        Assert.Null(failure.Status);
        Assert.DoesNotContain(ApiKey, failure.ToString());
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("""{"access_token":"","expires_in":60}""")]
    [InlineData("""{"access_token":"j"}""")]
    [InlineData("""{"access_token":"j","expires_in":0}""")]
    [InlineData("""{"access_token":"j","expires_in":1e300}""")]
    [InlineData("""{"access_token":"j","expires_in":1e12}""")]
    [InlineData("""{"access_token":"j","expires_in":5e11}""")]
    [InlineData("""{"access_token":"j","expires_in":1e-10}""")]
    [InlineData("""{"access_token":"j","expires_in":0.5}""")]
    public async Task A_200_that_is_not_a_token_fails_with_its_status(string body)
    {
        var (exchange, _, _) = Exchange(_ => Json(HttpStatusCode.OK, body));

        var failure = Reported.Failed<Token, Failure.Exchange>(await exchange.ExchangeAsync(default));

        Assert.Equal(200, failure.Status);
    }

    [Fact]
    public async Task A_request_that_outlasts_the_timeout_fails_as_a_connection_failure()
    {
        var time = new FakeTime();
        var hang = new HangingHandler();
        var exchange = new HttpExchange(Auth, null, time, new HttpClient(hang));

        var pending = exchange.ExchangeAsync(default);
        await Eventually.True(() => hang.Started);
        time.Advance(TimeSpan.FromSeconds(31));

        var failure = Reported.Failed<Token, Failure.Exchange>(await pending);
        Assert.Null(failure.Status);
    }

    private sealed class HangingHandler : HttpMessageHandler
    {
        public volatile bool Started;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Started = true;
            await Task.Delay(Timeout.Infinite, ct);
            throw new InvalidOperationException();
        }
    }

    [Fact]
    public void The_token_prints_without_its_jwt()
    {
        var token = new Token("secret-jwt", DateTimeOffset.UnixEpoch);

        Assert.DoesNotContain("secret-jwt", token.ToString());
    }
}
