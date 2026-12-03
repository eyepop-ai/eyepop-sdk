using System.Collections.Immutable;
using EyePop.Protocol;

namespace EyePop.Core;

/// <summary>
/// The waiting list: a source the server refuses with queue_full waits here instead of failing its Job. Only the head is
/// sent, and only when a slot may be free: a Job of the Pipeline ended, or the backoff timer ran out.
/// </summary>
internal static partial class Machine
{
    private static EyePopException QueueFull => new(ErrorKind.CommandRejected, "the server refused the command", error: "queue_full");

    private static State Enqueue(State state, OpenSource source, int index, Moment moment, List<Output> outputs, bool returned = false)
    {
        var waiting = state.Waiting.Insert(index, new Waiter(source.Id, moment.Elapsed, returned));
        outputs.Add(new Output.Deliver(source.Id, new Queued(index + 1, waiting.Count)));
        return state with { Waiting = waiting };
    }

    // The server refused the source for lack of room.
    private static State Refuse(State state, OpenSource source, Moment moment, List<Output> outputs)
    {
        if (state.Waiting.Any(w => w.Id == source.Id))
        {
            // Only the head is ever sent from the list, so only its refusal means anything.
            // The resend of an overloaded head is answered by this refusal too, so the head no longer waits for an answer.
            return state.Probe == source.Id
                ? ArmWaiting(RemoveUploads(state with { Probe = null, Sources = state.Sources.Replace(source, source with { SentAgain = false }) }, source.Id, outputs), moment, outputs)
                : state;
        }
        // A source the server accepted before held a slot, so the limit on newcomers does not apply to it. One it never accepted is a newcomer, however often it was sent.
        if (!source.Accepted && state.Waiting.Count >= state.Settings.WaitingLimit)
        {
            CloseJob(source, QueueFull, outputs);
            return Without(state, source, outputs);
        }
        // An accepted source came from the server's own queue, so it is ahead of the ones that waited before the drop.
        var index = source.Accepted ? state.Waiting.Count(w => w.Returned) : state.Waiting.Count;
        var s = RemoveUploads(state with { Sources = state.Sources.Replace(source, source with { SentAgain = false }) }, source.Id, outputs);
        return ArmWaiting(Enqueue(s, source, index, moment, outputs, returned: source.Accepted), moment, outputs);
    }

    // The timer is the backoff before the head is tried again, or the time left to the first wait bound if that is sooner.
    private static State ArmWaiting(State state, Moment moment, List<Output> outputs)
    {
        if (state.Phase != Phase.Open || state.Probe is not null || state.Timers.Any(t => t.Kind is TimerKind.Waiting))
        {
            return state;
        }
        var s = ExpireWaiting(state, moment, outputs);
        if (s.Waiting.IsEmpty)
        {
            return s;
        }
        var delay = BackoffPolicy.Delay(s.WaitAttempt, moment.Random, s.Settings);
        foreach (var waiter in s.Waiting.Where(w => !IsLive(s, w.Id)))
        {
            var left = waiter.Since + s.Settings.WaitBound - moment.Elapsed;
            delay = left < delay ? left : delay;
        }
        return Arm(s with { WaitAttempt = s.WaitAttempt + 1 }, delay, new TimerKind.Waiting(), outputs);
    }

    private static bool IsLive(State state, string id) => state.Sources.FirstOrDefault(s => s.Id == id)?.Source.Options.Live ?? false;

    // A live source waits without a bound, and the head being sent has an answer coming.
    private static State ExpireWaiting(State state, Moment moment, List<Output> outputs)
    {
        foreach (var waiter in state.Waiting)
        {
            if (waiter.Id == state.Probe || IsLive(state, waiter.Id) || moment.Elapsed - waiter.Since < state.Settings.WaitBound)
            {
                continue;
            }
            var source = state.Sources.First(s => s.Id == waiter.Id);
            CloseJob(source, new EyePopException(ErrorKind.CommandRejected, "the source waited too long for room", error: "queue_full"), outputs);
            state = Without(state, source, outputs);
        }
        return state;
    }

    // The head of the list, when nothing else is in the way: it is the only one sent, and not while a source sent again is unanswered.
    private static State TrySendHead(State state, Moment moment, List<Output> outputs)
    {
        if (state.Phase != Phase.Open || state.Waiting.IsEmpty || state.Probe is not null || state.Sources.Any(s => s.SentAgain))
        {
            return state;
        }
        var head = state.Sources.First(s => s.Id == state.Waiting[0].Id);
        // Cancelled while it was being sent, and the socket dropped before the server answered: it is not sent again.
        if (head.Stopping)
        {
            return TrySendHead(EndStopped(state, head, outputs), moment, outputs);
        }
        var s = CancelTimer(state with { Probe = head.Id }, new TimerKind.Waiting(), outputs);
        return Start(s, head, outputs);
    }

    // The server answered result, or said something about the source: it took it.
    private static State SourceTaken(State state, string id, Moment moment, List<Output> outputs)
    {
        if (OpenJob(state, id) is not { } source)
        {
            return state;
        }
        var s = source is { Accepted: true, SentAgain: false }
            ? state
            : state with { Sources = state.Sources.Replace(source, source with { SentAgain = false, Accepted = true }) };
        if (s.Probe != id)
        {
            return s;
        }
        // Progress: the clock of every source still waiting starts again.
        s = s with
        {
            Probe = null,
            WaitAttempt = 0,
            Waiting = s.Waiting.Where(w => w.Id != id).Select(w => w with { Since = moment.Elapsed }).ToImmutableList(),
        };
        return TrySendHead(s, moment, outputs);
    }

    // After every step: a slot freed by a Job that held one sends the head at once. Then the one invariant of the list: with the socket
    // open and sources waiting, either an answer is out (the head, or a source sent again), or the timer is armed, or the head goes now.
    // A handler that forgets a case cannot strand the list, since this is the only place that checks. The wait bound is checked here too.
    private static State AfterStep(State before, State after, Moment moment, List<Output> outputs)
    {
        if (after.Phase != Phase.Open || after.Waiting.IsEmpty)
        {
            return after;
        }
        var freed = outputs.OfType<Output.CloseJob>().Any(c =>
            before.Sources.Any(s => s.Id == c.JobId && s.Accepted) && !before.Waiting.Any(w => w.Id == c.JobId));
        var s = ExpireWaiting(after, moment, outputs);
        if (freed)
        {
            s = TrySendHead(s, moment, outputs);
        }
        return s.Probe is null && !s.Timers.Any(t => t.Kind is TimerKind.Waiting) ? TrySendHead(s, moment, outputs) : s;
    }

    // The server drops the running source and every source it queued; the ones waiting here were never queued there.
    private static State Preempt(State state, List<Output> outputs)
    {
        foreach (var waiter in state.Waiting)
        {
            var source = state.Sources.First(s => s.Id == waiter.Id);
            if (source.Stopping)
            {
                state = EndStopped(state, source, outputs);
                continue;
            }
            outputs.Add(new Output.Deliver(source.Id, new End(source.Id, EndReason.Preempted)));
            CloseJob(source, null, outputs);
            state = Without(state, source, outputs);
        }
        return CancelTimer(state with { WaitAttempt = 0 }, new TimerKind.Waiting(), outputs);
    }
}
