using System.Collections.Immutable;

namespace EyePop.Core;

/// <summary>A source refused for lack of room, in the waiting list. Since is when its wait bound started counting. Returned: it came back from a resend in this connect, so it stays ahead of those that waited before.</summary>
internal sealed record Waiter(string Id, TimeSpan Since, bool Returned = false);

/// <summary>Sources the server refused for lack of room, first in first out. Probe, when set, is one of the waiters; every waiter is also in <see cref="State.Sources"/>.</summary>
internal sealed record WaitingList
{
    public ImmutableList<Waiter> Waiters { get; init; } = ImmutableList<Waiter>.Empty;

    /// <summary>The head of the list, sent and not answered yet. Only one waiter is sent at a time.</summary>
    public string? Probe { get; init; }

    /// <summary>Refusals of the head since it was last accepted, which sets the backoff before the next try.</summary>
    public int Attempt { get; init; }

    public int Count => Waiters.Count;

    public bool IsEmpty => Waiters.IsEmpty;

    public bool Contains(string id) => Waiters.Any(w => w.Id == id);

    public WaitingList Insert(int index, Waiter waiter) => this with { Waiters = Waiters.Insert(index, waiter) };

    public WaitingList Without(string id) =>
        this with { Waiters = Waiters.RemoveAll(w => w.Id == id), Probe = Probe == id ? null : Probe };

    public WaitingList Keeping(Func<Waiter, bool> keep) => this with { Waiters = Waiters.RemoveAll(w => !keep(w)) };

    public WaitingList Probing(string id) => this with { Probe = id };

    public WaitingList WithoutProbe() => this with { Probe = null };

    public WaitingList AttemptCounted() => this with { Attempt = Attempt + 1 };

    public WaitingList AttemptsReset() => this with { Attempt = 0 };

    /// <summary>The probe was accepted: progress, so the clock of every source still waiting starts again.</summary>
    public WaitingList Taken(string id, TimeSpan now) => this with
    {
        Waiters = Waiters.Where(w => w.Id != id).Select(w => w with { Since = now }).ToImmutableList(),
        Probe = null,
        Attempt = 0,
    };

    /// <summary>A new socket opened: nothing is sent on it yet, and no waiter came back from a resend on it.</summary>
    public WaitingList Reopened() => this with
    {
        Waiters = Waiters.Select(w => w with { Returned = false }).ToImmutableList(),
        Probe = null,
        Attempt = 0,
    };
}
