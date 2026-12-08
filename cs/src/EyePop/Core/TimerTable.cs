using System.Collections.Immutable;

namespace EyePop.Core;

internal abstract record TimerKind
{
    private TimerKind() { }

    public sealed record Backoff : TimerKind;

    public sealed record Liveness : TimerKind;

    public sealed record Waiting : TimerKind;

    public sealed record Resend(string SourceId) : TimerKind;
}

internal sealed record ArmedTimer(int Id, TimerKind Kind);

internal sealed record TimerTable
{
    public int Next { get; init; } = 1;

    /// <summary>An Elapsed for an id not here is stale.</summary>
    public ImmutableList<ArmedTimer> Armed { get; init; } = ImmutableList<ArmedTimer>.Empty;

    public bool IsArmed<TKind>() where TKind : TimerKind => Armed.Any(t => t.Kind is TKind);

    public (TimerTable Table, int Id) Arm(TimerKind kind) =>
        (this with { Next = Next + 1, Armed = Armed.Add(new ArmedTimer(Next, kind)) }, Next);

    public TimerTable Without(ArmedTimer timer) => this with { Armed = Armed.Remove(timer) };

    public TimerTable Cleared() => this with { Armed = ImmutableList<ArmedTimer>.Empty };
}
