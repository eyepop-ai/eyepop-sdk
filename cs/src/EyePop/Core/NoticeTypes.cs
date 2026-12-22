using EyePop.Protocol;

namespace EyePop.Core;

/// <summary>The Message and Event types a handler can be registered for, with the wire name of each.</summary>
internal static class NoticeTypes
{
    public static readonly IReadOnlyDictionary<Type, string> Names = new Dictionary<Type, string>
    {
        [typeof(StartMessage)] = "start",
        [typeof(PredictionMessage)] = "prediction",
        [typeof(DroppedMessage)] = "dropped",
        [typeof(UsageMessage)] = "usage",
        [typeof(EndMessage)] = "end",
        [typeof(QueuedMessage)] = "queued",
        [typeof(RetryingMessage)] = "retrying",
        [typeof(ReconnectingMessage)] = "reconnecting",
        [typeof(ReconnectedMessage)] = "reconnected",
        [typeof(OpenedEvent)] = "opened",
        [typeof(ClosedEvent)] = "closed",
        [typeof(FailedEvent)] = "failed",
    };
}
