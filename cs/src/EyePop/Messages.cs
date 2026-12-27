using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace EyePop;

// Not abstract: a message of a type this version does not know decodes to a bare Message.
[JsonPolymorphic(TypeDiscriminatorPropertyName = "type", IgnoreUnrecognizedTypeDiscriminators = true)]
[JsonDerivedType(typeof(ResultMessage), "result")]
[JsonDerivedType(typeof(Send), "send")]
[JsonDerivedType(typeof(Credit), "credit")]
[JsonDerivedType(typeof(StartMessage), "start")]
[JsonDerivedType(typeof(PredictionMessage), "prediction")]
[JsonDerivedType(typeof(DroppedMessage), "dropped")]
[JsonDerivedType(typeof(UsageMessage), "usage")]
[JsonDerivedType(typeof(StatusMessage), "status")]
[JsonDerivedType(typeof(WarningMessage), "warning")]
[JsonDerivedType(typeof(EndMessage), "end")]
[JsonDerivedType(typeof(Done), "done")]
[JsonDerivedType(typeof(Pong), "pong")]
[JsonDerivedType(typeof(ErrorMessage), "error")]
internal record Message;

internal sealed record ResultMessage : Message
{
    [JsonPropertyName("id")] public string Id { get; init; } = "";
}

internal sealed record Send : Message, IUploadEvent
{
    [JsonPropertyName("id")] public string Id { get; init; } = "";
    [JsonPropertyName("credit")] public long CreditBytes { get; init; }
    [JsonPropertyName("member")] public long? Member { get; init; }
}

internal sealed record Credit : Message, IUploadEvent
{
    [JsonPropertyName("id")] public string Id { get; init; } = "";
    [JsonPropertyName("bytes")] public long Bytes { get; init; }
    [JsonPropertyName("member")] public long? Member { get; init; }
}

internal sealed record StartMessage : Message
{
    [JsonPropertyName("id")] public string Id { get; init; } = "";
    [JsonPropertyName("mediaId")] public string? MediaId { get; init; }
}

internal sealed record PredictionMessage : Message
{
    [JsonPropertyName("id")] public string Id { get; init; } = "";
    [JsonPropertyName("prediction")] public Prediction Prediction { get; init; } = new();
}

internal sealed record DroppedMessage : Message
{
    [JsonPropertyName("id")] public string Id { get; init; } = "";
    [JsonPropertyName("count")] public long Count { get; init; }
}

internal sealed record UsageMessage : Message
{
    [JsonPropertyName("id")] public string Id { get; init; } = "";
    [JsonPropertyName("milliComputeUnits")] public long MilliComputeUnits { get; init; }
}

internal sealed record StatusMessage : Message
{
    [JsonPropertyName("id")] public string Id { get; init; } = "";
    [JsonPropertyName("state")] public string State { get; init; } = "";
    [JsonPropertyName("message")] public string? Message { get; init; }
    [JsonPropertyName("ability")] public string? Ability { get; init; }
}

internal sealed record WarningMessage : Message
{
    [JsonPropertyName("id")] public string Id { get; init; } = "";
    [JsonPropertyName("message")] public string? Message { get; init; }
    [JsonPropertyName("info")] public JsonObject? Info { get; init; }
}

internal sealed record EndMessage : Message, IUploadEvent
{
    [JsonPropertyName("id")] public string Id { get; init; } = "";
    [JsonPropertyName("reason")] public string Reason { get; init; } = "";
    [JsonPropertyName("message")] public string? Message { get; init; }
    [JsonPropertyName("milliComputeUnits")] public long? MilliComputeUnits { get; init; }
    [JsonPropertyName("droppedFrames")] public long? DroppedFrames { get; init; }
}

internal static class EndReason
{
    public const string Eos = "eos";
    public const string Error = "error";
    public const string Preempted = "preempted";
    public const string Stopped = "stopped";
}

internal sealed record Done : Message;

internal sealed record Pong : Message
{
    [JsonPropertyName("id")] public string Id { get; init; } = "";
}

internal sealed record ErrorMessage : Message
{
    [JsonPropertyName("id")] public string? Id { get; init; }
    [JsonPropertyName("error")] public string Error { get; init; } = "";
    [JsonPropertyName("message")] public string Message { get; init; } = "";
}
