using System.Text.Json.Nodes;
using EyePop.Protocol;

namespace EyePop;

/// <summary>Added by the Pipeline, never sent by the server: a Job in flight sees it before each reconnect attempt.</summary>
/// <param name="Cause">The failure the reconnect follows.</param>
/// <param name="Attempt">The number of this attempt, from 1.</param>
/// <param name="Delay">How long the Pipeline waits before the attempt.</param>
public sealed record Reconnecting(EyePopException Cause, int Attempt, TimeSpan Delay) : JobMessage
{
    /// <summary>Writes the message as JSON.</summary>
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
/// <param name="Position">The place of the source in the waiting list when it started to wait. 1 is the head.</param>
/// <param name="Waiting">The number of sources waiting at that moment, this one included.</param>
public sealed record Queued(int Position, int Waiting) : JobMessage
{
    /// <summary>Writes the message as JSON.</summary>
    public override JsonNode ToJson() => new QueuedMessage(Position, Waiting).ToJson();
}

/// <summary>Added by the Pipeline, never sent by the server: the new socket is open and the sources were sent again. A Job sees it after the reconnect, never after a first connect.</summary>
public sealed record Reconnected : JobMessage
{
    /// <summary>Writes the message as JSON.</summary>
    public override JsonNode ToJson() => new ReconnectedMessage().ToJson();
}
