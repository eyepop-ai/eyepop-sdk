using System.Net;
using System.Text;
using System.Text.Json;

namespace EyePop;

internal sealed record Answer(HttpStatusCode Status, TimeSpan RetryAfter, byte[] Body)
{
    public T Read<T>() where T : class
    {
        var status = (int)Status;
        if (status is < 200 or > 299)
        {
            var bodyText = Encoding.UTF8.GetString(Body);
            throw Refusal.Of(status, bodyText, RetryAfter);
        }

        try
        {
            return JsonSerializer.Deserialize<T>(Body, Json.Options) ?? throw new EyePopException(ErrorCode.UnexpectedAnswer);
        }
        catch (JsonException failure)
        {
            throw new EyePopException(ErrorCode.UnexpectedAnswer, innerException: failure);
        }
    }
}
