namespace EyePop.Core;

/// <summary>A handler as the core knows it: its identity and the Message or Event type it is called for.</summary>
internal sealed record Registration(string Id, string Type);

/// <summary>A Message a reader pulled from one Run, or an Event of the Pipeline, named by its wire type. An Event has no Run.</summary>
internal sealed record Notice(string Type, string? RunId = null);

/// <summary>One call of a handler, with the Run its Message was pulled from.</summary>
internal sealed record Call(string HandlerId, string? RunId);

internal static class Dispatch
{
    /// <summary>The calls for the notice, in registration order. Which Runs get a Message is the core's delivery; this maps each notice a reader pulled to its calls.</summary>
    public static IReadOnlyList<Call> Calls(IReadOnlyList<Registration> registrations, Notice notice) =>
        registrations.Where(r => r.Type == notice.Type).Select(r => new Call(r.Id, notice.RunId)).ToList();
}
