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
            PredictionMessage prediction => answer with { Predictions = [.. answer.Predictions!, prediction.Prediction] },
            UsageMessage usage => answer with { MilliComputeUnits = usage.MilliComputeUnits },
            EndMessage end => answer with
            {
                MilliComputeUnits = end.MilliComputeUnits ?? answer.MilliComputeUnits,
                EndedEarly = end.Reason is EndReason.Preempted or EndReason.Stopped,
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
            Predictions = Predictions ?? throw new EyePopException(ErrorCode.UnexpectedAnswer),
            ComputeUnits = computeUnits,
        };
    }
}
