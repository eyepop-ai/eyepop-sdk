using System.Text.Json;
using System.Text.Json.Serialization;

namespace EyePop;

internal static class Json
{
    public static readonly JsonSerializerOptions Options = new()
    {
        AllowOutOfOrderMetadataProperties = true,
        // The schemas allow no null for an optional field, so an unset field is left out.
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };
}
