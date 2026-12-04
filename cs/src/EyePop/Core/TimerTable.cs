using System.Collections.Immutable;

namespace EyePop.Core;

/// <summary>What a timer the step armed is for, so that its <see cref="Input.Elapsed"/> means something.</summary>
internal abstract record TimerKind
{
    private TimerKind() { }

    /// <summary>The wait before a reconnect opens its socket.</summary>
    public sealed record Backoff : TimerKind;

    /// <summary>Checks that a socket the shell is reading from has not gone silent. It is armed lazily: see <see cref="Listening.Since"/>.</summary>
    public sealed record Liveness : TimerKind;

    /// <summary>The backoff before the head of the waiting list is sent again.</summary>
    public sealed record Waiting : TimerKind;

    /// <summary>The backoff before a source is sent again.</summary>
    public sealed record Resend(string SourceId) : TimerKind;
}

/// <summary>A timer the shell runs for the step: it answers with <see cref="Input.Elapsed"/> when Id's delay ran out, unless the step cancelled it.</summary>
internal sealed record ArmedTimer(int Id, TimerKind Kind);

internal sealed record TimerTable
{
    /// <summary>The id the next timer gets.</summary>
    public int Next { get; init; } = 1;

    /// <summary>The timers the step has armed and not yet seen elapse or cancelled. An Elapsed for any other id is stale.</summary>
    public ImmutableList<ArmedTimer> Armed { get; init; } = ImmutableList<ArmedTimer>.Empty;

    public bool IsArmed<TKind>() where TKind : TimerKind => Armed.Any(t => t.Kind is TKind);

    public (TimerTable Table, int Id) Arm(TimerKind kind) =>
        (this with { Next = Next + 1, Armed = Armed.Add(new ArmedTimer(Next, kind)) }, Next);

    public TimerTable Without(ArmedTimer timer) => this with { Armed = Armed.Remove(timer) };

    public TimerTable Cleared() => this with { Armed = ImmutableList<ArmedTimer>.Empty };
}
