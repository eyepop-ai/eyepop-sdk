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

/// <summary>
/// Added by the Pipeline, never sent by the server: the source was refused for lack of room and waits its turn. A Job gets it
/// when its source starts to wait, and again when a source sent again after a reconnect goes back to the list. Position 1 is the head of the waiting list; Waiting counts the sources waiting then.
/// </summary>
public sealed record Queued(int Position, int Waiting) : JobMessage
{
    public override JsonNode ToJson() => new QueuedMessage(Position, Waiting).ToJson();
}

/// <summary>Added by the Pipeline: the new socket is open and the sources were sent again.</summary>
public sealed record Reconnected : JobMessage
{
    public override JsonNode ToJson() => new ReconnectedMessage().ToJson();
}
