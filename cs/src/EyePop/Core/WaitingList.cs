using System.Collections.Immutable;

namespace EyePop.Core;

/// <summary>Returned: it came back from a resend in this connect, so it stays ahead of those that waited before.</summary>
internal sealed record Waiter(string Id, TimeSpan Since, bool Returned = false);

internal sealed record WaitingList
{
    public ImmutableList<Waiter> Waiters { get; init; } = ImmutableList<Waiter>.Empty;

    /// <summary>The head, sent and not yet answered.</summary>
    public string? Probe { get; init; }

    public int Attempt { get; init; }

    public int Count => Waiters.Count;

    public bool IsEmpty => Waiters.IsEmpty;

    public bool Contains(string id) => Waiters.Any(w => w.Id == id);

    /// <summary>It waits and is not on the wire: only the probe is.</summary>
    public bool HoldsBack(string id) => Contains(id) && Probe != id;

    public WaitingList Insert(int index, Waiter waiter) => this with { Waiters = Waiters.Insert(index, waiter) };

    public WaitingList Without(string id) =>
        this with { Waiters = Waiters.RemoveAll(w => w.Id == id), Probe = Probe == id ? null : Probe };

    public WaitingList Keeping(Func<Waiter, bool> keep) => this with { Waiters = Waiters.RemoveAll(w => !keep(w)) };

    public WaitingList Probing(string id) => this with { Probe = id };

    public WaitingList WithoutProbe() => this with { Probe = null };

    public WaitingList AttemptCounted() => this with { Attempt = Attempt + 1 };

    public WaitingList AttemptsReset() => this with { Attempt = 0 };

    public WaitingList Taken(string id, TimeSpan now) => this with
    {
        Waiters = Waiters.Where(w => w.Id != id).Select(w => w with { Since = now }).ToImmutableList(),
        Probe = null,
        Attempt = 0,
    };

    public WaitingList Reopened() => this with
    {
        Waiters = Waiters.Select(w => w with { Returned = false }).ToImmutableList(),
        Probe = null,
        Attempt = 0,
    };
}
