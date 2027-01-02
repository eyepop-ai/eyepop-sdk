using System.Text.Json;

namespace EyePop;

internal static class Refusal
{
    public static EyePopException Of(int status, string body, string codeField, TimeSpan retryAfter)
    {
        var json = Parsed(body);
        var error = Property(json, "error");
        var bodyCode = Text(Property(json, codeField));
        var code = RefusalCodes.Of(status, bodyCode);
        var message = Text(Property(json, "message"));
        if (code != bodyCode)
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
