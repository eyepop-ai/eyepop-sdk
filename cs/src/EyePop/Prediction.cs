using System.Text.Json.Serialization;

namespace EyePop;

/// <summary>One prediction of a <see cref="Result"/>: a photo, or one frame of an address.</summary>
public sealed record Prediction : Protocol.Prediction
{
    /// <summary>A prediction that found nothing.</summary>
    public Prediction() => base.Objects = [];

    private Prediction(Protocol.Prediction prediction) : base(prediction) => base.Objects = prediction.Objects ?? [];

    /// <summary>Every object found. Empty when nothing was found.</summary>
    [JsonPropertyName("objects")]
    public new List<PredictedObject> Objects
    {
        get => base.Objects ?? [];
        init => base.Objects = value;
    }

    internal static Prediction Listed(Protocol.Prediction prediction) => new(prediction);
}
