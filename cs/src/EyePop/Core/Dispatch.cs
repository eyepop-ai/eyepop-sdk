namespace EyePop.Core;

/// <summary>A handler as the core knows it: its identity and the Message or Event type it is called for.</summary>
internal sealed record Registration(string Id, string Type);

/// <summary>A Message a reader pulled from one Run, or an Event of the Pipeline, named by its wire type.</summary>
internal sealed record Notice(string Type);

internal static class Dispatch
{
    /// <summary>The handlers called for the notice, in registration order. A Message that reaches N open Runs is N notices, an Event is one.</summary>
    public static IReadOnlyList<Registration> HandlersFor(IReadOnlyList<Registration> registrations, Notice notice) =>
        registrations.Where(r => r.Type == notice.Type).ToList();
}
