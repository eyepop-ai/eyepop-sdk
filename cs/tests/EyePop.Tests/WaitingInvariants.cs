using EyePop.Core;

namespace EyePop.Tests;

/// <summary>What must hold of the waiting list after every event of a <see cref="RandomWaitingRun"/>. Each returns what is wrong, or null.</summary>
internal static class WaitingInvariants
{
    public static string? NeverStranded(RandomWaitingRun run)
    {
        var state = run.State;
        if (state.Waiting.Waiters.Select(w => w.Id).Distinct().Count() != state.Waiting.Count)
        {
            return "a source is in the waiting list twice";
        }
        if (state.Waiting.Waiters.Any(w => state.Sources.All(s => s.Id != w.Id)))
        {
            return "a waiting source is not an open source";
        }
        if (state.Waiting.Probe is { } probe && state.Waiting.Waiters.All(w => w.Id != probe))
        {
            return "the probe is not in the waiting list";
        }
        // The flag says a resend is unanswered and the head waits for it. A waiting source is sent only as the probe, which has its own gate.
        if (state.Waiting.Waiters.Any(w => state.Sources.First(s => s.Id == w.Id).Send == SendState.SentAgain))
        {
            return "a source in the waiting list is marked as sent again";
        }
        // With the socket open and sources waiting, what will move the list is named for the probe, or for the lack of one.
        if (state.Phase == Phase.Open && !state.Waiting.IsEmpty)
        {
            var moves = state.Waiting.Probe is { } head
                ? run.IsBeingSent(head) || state.Timers.Armed.Any(t => t.Kind is TimerKind.Resend resend && resend.SourceId == head)
                : state.Timers.Armed.Any(t => t.Kind is TimerKind.Waiting) || state.Sources.Any(s => s.Send == SendState.SentAgain && run.IsBeingSent(s.Id));
            if (!moves)
            {
                return $"the waiting list is not empty, the socket is open, and nothing will send the head (probe {state.Waiting.Probe ?? "none"})";
            }
        }
        return null;
    }

    public static string? FirstInFirstOut(RandomWaitingRun run)
    {
        var state = run.State;
        var order = state.Waiting.Waiters
            .Where(w => state.Sources.First(s => s.Id == w.Id) is { Accepted: false })
            .Select(w => run.JoinOrder[w.Id])
            .ToList();
        return order.SequenceEqual(order.Order())
            ? null
            : $"sources the server never accepted are out of order in the list: {string.Join(",", state.Waiting.Waiters.Select(w => w.Id))}";
    }

    public static string? NoSetSourceSentTwice(RandomWaitingRun run) => run.DoubleSend;
}
