using System.Text.Json;

namespace EyePop;

internal static class Json
{
    public static readonly JsonSerializerOptions Options = new()
    {
        AllowOutOfOrderMetadataProperties = true,
    };
}
