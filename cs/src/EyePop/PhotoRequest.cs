using System.Text.Json;

namespace EyePop;

internal static class PhotoRequest
{
    public static string Json(Pop pop, SourceOptions options)
    {
        var request = JsonSerializer.SerializeToNode(options, EyePop.Json.Options)!.AsObject();
        request["pop"] = JsonSerializer.SerializeToNode(pop, EyePop.Json.Options);
        return request.ToJsonString();
    }
}
