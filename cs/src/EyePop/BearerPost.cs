using System.Net.Http.Headers;

namespace EyePop;

internal static class BearerPost
{
    public static async Task<Answer> PostAsync(
        this HttpClient httpClient, Uri url, string bearer, HttpContent? content, CancellationToken cancellationToken)
    {
        if (!bearer.All(character => character is > ' ' and <= '~'))
            throw new EyePopException(ErrorCode.Unauthorized);

        using var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = content };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
        try
        {
            using var response = await httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
            var body = await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
            var retryAfter = response.Headers.RetryAfter?.Delta ?? TimeSpan.Zero;
            return new Answer(response.StatusCode, retryAfter, body);
        }
        catch (Exception failure) when (failure is HttpRequestException or IOException)
        {
            throw new EyePopException(ErrorCode.ConnectionFailed, innerException: failure);
        }
    }
}
