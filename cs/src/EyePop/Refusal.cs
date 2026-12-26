using System.Text.Json;

namespace EyePop;

internal static class Refusal
{
    public static EyePopException Of(int status, string body, TimeSpan retryAfter)
    {
        var json = Parsed(body);
        var error = Property(json, "error");
        var errorText = Text(error);
        var code = RefusalCodes.Of(status, errorText);
        var message = Text(Property(json, "message"));
        if (code != errorText)
            message ??= Text(Property(error, "message")) ?? body;
        return new EyePopException(code, message) { RetryAfter = retryAfter };
    }

    private static JsonElement Parsed(string body)
    {
        try
        {
            return JsonElement.Parse(body);
        }
        catch (JsonException)
        {
            return default;
        }
    }

    private static JsonElement Property(JsonElement json, string name) =>
        json.ValueKind == JsonValueKind.Object && json.TryGetProperty(name, out var value) ? value : default;

    private static string? Text(JsonElement json) => json.ValueKind == JsonValueKind.String ? json.GetString() : null;
}
