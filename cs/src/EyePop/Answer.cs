using System.Net;
using System.Text;
using System.Text.Json;

namespace EyePop;

internal sealed record Answer(HttpStatusCode Status, TimeSpan RetryAfter, byte[] Body)
{
    public static async Task<Answer> ReadToEndAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        using (response)
        {
            var retryAfter = response.Headers.RetryAfter?.Delta ?? TimeSpan.Zero;
            var body = await ReadBodyAsync(response, cancellationToken).ConfigureAwait(false);
            return new Answer(response.StatusCode, retryAfter, body);
        }
    }

    public T Read<T>() where T : class
    {
        if ((int)Status is < 200 or > 299)
            throw ToRefusal(codeField: "error");

        try
        {
            return JsonSerializer.Deserialize<T>(Body, Json.Options) ?? throw new EyePopException(ErrorCode.UnexpectedAnswer);
        }
        catch (JsonException failure)
        {
            throw new EyePopException(ErrorCode.UnexpectedAnswer, innerException: failure);
        }
    }

    public EyePopException ToRefusal(string codeField)
    {
        var bodyText = Encoding.UTF8.GetString(Body);
        return Refusal.Of((int)Status, bodyText, codeField, RetryAfter);
    }

    private static async Task<byte[]> ReadBodyAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        try
        {
            return await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception failure) when (failure is HttpRequestException or IOException)
        {
            // The status alone says that the token is refused, which the app needs to know more than that the body was lost.
            if (response.StatusCode == HttpStatusCode.Unauthorized)
                return [];
            throw new EyePopException(ErrorCode.ConnectionFailed, innerException: failure);
        }
    }
}
