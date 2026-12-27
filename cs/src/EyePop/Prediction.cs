using System.Text.Json.Serialization;

namespace EyePop;

/// <summary>One prediction of a <see cref="Result"/>: a photo, or one frame of an address.</summary>
public sealed record Prediction : Protocol.Prediction
{
    /// <summary>Every object found. Empty when nothing was found.</summary>
    [JsonPropertyName("objects")]
    public new IReadOnlyList<PredictedObject> Objects { get; init; } = [];

    private Prediction(Protocol.Prediction prediction) : base(prediction) { }

    internal static Prediction Listed(Protocol.Prediction prediction)
    {
        List<PredictedObject> objects = prediction.Objects ?? [];
        var objectsListed = prediction with { Objects = objects };
        return new Prediction(objectsListed) { Objects = objects };
    }
}
