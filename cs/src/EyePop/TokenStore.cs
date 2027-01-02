using System.Net;
using System.Text.Json.Serialization;

namespace EyePop;

internal sealed class TokenStore(Settings settings, HttpClient httpClient, TimeProvider timeProvider)
{
    private static readonly TimeSpan RenewEarly = TimeSpan.FromSeconds(60);

    private readonly Lock gate = new();
    private Task<Token>? exchange;
    private readonly HashSet<string> refused = [];

    public async Task<string> TokenAsync(CancellationToken cancellationToken)
    {
        var credential = settings.RequireCredential();
        if (AccountJwt.NamesAnAccount(credential))
            return UnlessRefused(credential);

        var held = ExchangeUnlessReplaced(stale: null);
        var token = await held.WaitAsync(cancellationToken).ConfigureAwait(false);
        if (!IsRefused(token.Value) && timeProvider.GetUtcNow() < token.RenewAt)
            return token.Value;

        var renewed = ExchangeUnlessReplaced(stale: held);
        var renewedToken = await renewed.WaitAsync(cancellationToken).ConfigureAwait(false);
        return UnlessRefused(renewedToken.Value);
    }

    public async Task<HttpResponseMessage> SendAsync(
        Func<string, Task<HttpResponseMessage>> sendWithTokenAsync, CancellationToken cancellationToken)
    {
        var token = await TokenAsync(cancellationToken).ConfigureAwait(false);
        var response = await sendWithTokenAsync(token).ConfigureAwait(false);
        if (response.StatusCode != HttpStatusCode.Unauthorized)
            return response;

        response.Dispose();
        Refuse(token);
        var renewedToken = await TokenAsync(cancellationToken).ConfigureAwait(false);
        var renewedResponse = await sendWithTokenAsync(renewedToken).ConfigureAwait(false);
        if (renewedResponse.StatusCode == HttpStatusCode.Unauthorized)
            Refuse(renewedToken);
        return renewedResponse;
    }

    public void Refuse(string token)
    {
        lock (gate)
            refused.Add(token);
    }

    private bool IsRefused(string token)
    {
        lock (gate)
            return refused.Contains(token);
    }

    private string UnlessRefused(string token) =>
        IsRefused(token) ? throw new EyePopException(ErrorCode.Unauthorized) : token;

    private Task<Token> ExchangeUnlessReplaced(Task<Token>? stale)
    {
        lock (gate)
        {
            if (exchange is null || exchange == stale || exchange.IsFaulted || exchange.IsCanceled)
                exchange = Retry.TryOnceAsync(ExchangeCredentialAsync, settings.Timeout, timeProvider, CancellationToken.None);
            return exchange;
        }
    }

    private async Task<Token> ExchangeCredentialAsync(CancellationToken cancellationToken)
    {
        var url = ExchangeUrl();
        var credential = settings.RequireCredential();
        var response = await httpClient.PostAsync(url, credential, content: null, cancellationToken).ConfigureAwait(false);
        var answer = await Answer.ReadToEndAsync(response, cancellationToken).ConfigureAwait(false);
        var exchanged = answer.Read<ExchangeAnswer>();
        if (string.IsNullOrEmpty(exchanged.AccessToken) || exchanged.ExpiresIn <= 0)
            throw new EyePopException(ErrorCode.UnexpectedAnswer);

        var lifetime = TimeSpan.FromSeconds(exchanged.ExpiresIn);
        var renewAt = timeProvider.GetUtcNow() + lifetime - RenewEarly;
        return new Token(exchanged.AccessToken, renewAt);
    }

    private Uri ExchangeUrl()
    {
        var query = settings.AccountUuid is { } accountUuid ? $"?account_uuid={Uri.EscapeDataString(accountUuid)}" : "";
        return new Uri(settings.AuthUrl, $"/v1/auth/authenticate{query}");
    }

    private sealed record Token(string Value, DateTimeOffset RenewAt);

    private sealed record ExchangeAnswer
    {
        [JsonPropertyName("access_token")] public string? AccessToken { get; init; }
        [JsonPropertyName("expires_in")] public double ExpiresIn { get; init; }
    }
}
