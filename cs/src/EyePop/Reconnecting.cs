using System.Text.Json.Nodes;
using EyePop.Protocol;

namespace EyePop;

/// <summary>Added by the Pipeline, never sent by the server: a Job in flight sees it before each reconnect attempt.</summary>
public sealed record Reconnecting(EyePopException Cause, int Attempt, TimeSpan Delay) : JobMessage
{
    public override JsonNode ToJson() =>
        new ReconnectingMessage(
            new ReconnectingMessageCause(Cause.Kind.ToWire(), Cause.Status, Cause.CloseCode, Cause.Error),
            Attempt,
            (long)Delay.TotalMilliseconds).ToJson();
}

/// <summary>Added by the Pipeline: the new socket is open and the sources were sent again.</summary>
public sealed record Reconnected : JobMessage
{
    public override JsonNode ToJson() => new ReconnectedMessage().ToJson();
}
