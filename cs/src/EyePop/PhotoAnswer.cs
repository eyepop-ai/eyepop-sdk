using System.Text.Json.Serialization;

namespace EyePop;

internal sealed record PhotoAnswer
{
    [JsonPropertyName("predictions")] public IReadOnlyList<Prediction>? Predictions { get; init; }
    [JsonPropertyName("milliComputeUnits")] public long MilliComputeUnits { get; init; }

    public Result ToResult(object source) => new()
    {
        Source = source,
        Predictions = Predictions ?? throw new EyePopException(ErrorCode.UnexpectedAnswer),
        ComputeUnits = MilliComputeUnits / 1000.0,
    };
}
