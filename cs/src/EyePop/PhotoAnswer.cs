using System.Text.Json.Serialization;

namespace EyePop;

internal sealed record PhotoAnswer
{
    public static readonly PhotoAnswer New = new() { Predictions = [] };

    [JsonPropertyName("predictions")] public IReadOnlyList<Prediction>? Predictions { get; init; }
    [JsonPropertyName("milliComputeUnits")] public long MilliComputeUnits { get; init; }
    [JsonIgnore] public bool EndedEarly { get; init; }

    public static PhotoAnswer Collect(PhotoAnswer answer, Message message) =>
        message switch
        {
            { Prediction: { } prediction } => answer with { Predictions = [.. answer.Predictions!, prediction.Prediction] },
            { Usage: { } usage } => answer with { MilliComputeUnits = usage.MilliComputeUnits ?? 0 },
            { End: { } end } => answer with
            {
                MilliComputeUnits = end.MilliComputeUnits ?? answer.MilliComputeUnits,
                EndedEarly = end.Reason is Reason.Preempted or Reason.Stopped,
            },
            _ => answer,
        };

    public Result ToResult(object source)
    {
        var computeUnits = MilliComputeUnits / 1000.0;
        if (EndedEarly)
        {
            var stopped = new EyePopException(ErrorCode.Stopped);
            return new Result { Source = source, ComputeUnits = computeUnits, Error = stopped };
        }
        return new Result
        {
            Source = source,
            Predictions = [.. (Predictions ?? throw new EyePopException(ErrorCode.UnexpectedAnswer)).Select(prediction => prediction.WithObjectsListed())],
            ComputeUnits = computeUnits,
        };
    }
}
