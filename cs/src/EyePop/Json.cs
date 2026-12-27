using System.Text.Json;
using System.Text.Json.Serialization;

namespace EyePop;

internal static class Json
{
    public static readonly JsonSerializerOptions Options = new(Converter.Settings)
    {
        AllowOutOfOrderMetadataProperties = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };
}
