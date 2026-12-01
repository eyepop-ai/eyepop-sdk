using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Nodes;
using EyePop.Core;

namespace EyePop.Shell;

/// <summary>Trades the API key for a short-lived token. Nothing it reports holds the key or the token.</summary>
internal sealed class HttpExchange : IExchange
{
    // One client for the process, as HttpClient is meant to be used. Pooled connections are recycled, so a
    // long-running process notices a changed DNS record of the auth service.
    private static readonly HttpClient Shared = new(new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(5) })
    {
        Timeout = Timeout.InfiniteTimeSpan,
    };
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(30);

    private readonly HttpClient _http;
    private readonly Auth.Exchange _auth;
    private readonly Guid? _accountUuid;
    private readonly TimeProvider _time;

    public HttpExchange(Auth.Exchange auth, Guid? accountUuid, TimeProvider time, HttpClient? http = null)
    {
        _auth = auth;
        _accountUuid = accountUuid;
        _time = time;
        _http = http ?? Shared;
    }

    public async Task<Outcome<Token>> ExchangeAsync(CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, Url());
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _auth.ApiKey);
        using var timeout = new CancellationTokenSource(RequestTimeout, _time);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, timeout.Token);
        try
        {
            using var response = await _http.SendAsync(request, linked.Token).ConfigureAwait(false);
            var status = (int)response.StatusCode;
            if (!response.IsSuccessStatusCode)
            {
                var after = response.Headers.TryGetValues("Retry-After", out var values) ? values.FirstOrDefault() : null;
                return new Outcome<Token>.Failed(new Failure.Exchange(status, RetryAfter.Parse(after, _time.GetUtcNow())));
            }
            var body = await response.Content.ReadAsStringAsync(linked.Token).ConfigureAwait(false);
            return ParseToken(body, status);
        }
        catch (HttpRequestException)
        {
            return new Outcome<Token>.Failed(new Failure.Exchange(null));
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return new Outcome<Token>.Failed(new Failure.Exchange(null));
        }
    }

    // A 200 that is not a token is not something a retry would fix.
    private Outcome<Token> ParseToken(string body, int status)
    {
        try
        {
            if (JsonNode.Parse(body) is JsonObject obj
                && obj["access_token"] is JsonValue jwt && jwt.TryGetValue<string>(out var text) && text.Length > 0
                && obj["expires_in"] is JsonValue expires && expires.TryGetValue<double>(out var seconds) && seconds >= 1)
            {
                return new Outcome<Token>.Ok(new Token(text, _time.GetUtcNow() + TimeSpan.FromSeconds(seconds)));
            }
        }
        // An expires_in beyond what a TimeSpan or DateTimeOffset holds is as unusable as a missing one.
        catch (Exception e) when (e is JsonException or OverflowException or ArgumentOutOfRangeException)
        {
        }
        return new Outcome<Token>.Failed(new Failure.Exchange(status));
    }

    private Uri Url()
    {
        var builder = new UriBuilder(_auth.AuthUrl);
        builder.Path = builder.Path.TrimEnd('/') + "/v1/auth/authenticate";
        builder.Query = _accountUuid is { } account ? $"account_uuid={account:N}" : "";
        return builder.Uri;
    }
}
