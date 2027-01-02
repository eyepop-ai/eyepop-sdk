using System.Net.Http.Headers;

namespace EyePop;

internal static class BearerRequest
{
    public static Task<HttpResponseMessage> PostAsync(
        this HttpClient httpClient, Uri url, string bearer, HttpContent? content, CancellationToken cancellationToken) =>
        SendAsync(httpClient, HttpMethod.Post, url, bearer, content, cancellationToken);

    public static Task<HttpResponseMessage> GetAsync(
        this HttpClient httpClient, Uri url, string bearer, CancellationToken cancellationToken) =>
        SendAsync(httpClient, HttpMethod.Get, url, bearer, content: null, cancellationToken);

    private static async Task<HttpResponseMessage> SendAsync(
        HttpClient httpClient, HttpMethod method, Uri url, string bearer, HttpContent? content, CancellationToken cancellationToken)
    {
        if (!bearer.All(character => character is > ' ' and <= '~'))
            throw new EyePopException(ErrorCode.Unauthorized);

        using var request = new HttpRequestMessage(method, url) { Content = content };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
        try
        {
            return await httpClient
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception failure) when (failure is HttpRequestException or IOException)
        {
            throw new EyePopException(ErrorCode.ConnectionFailed, innerException: failure);
        }
    }
}
