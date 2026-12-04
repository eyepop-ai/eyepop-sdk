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

    private static Step Enqueue(Step step, OpenSource source, int index, Moment moment, bool returned = false)
    {
        var state = step.State;
        var waiting = state.Waiting.Insert(index, new Waiter(source.Id, moment.Elapsed, returned));
        return step.Emit(new Output.Deliver(source.Id, new Queued(index + 1, waiting.Count))).With(state with { Waiting = waiting });
    }

    // The server refused the source for lack of room.
    private static Step Refuse(Step step, OpenSource source, Moment moment)
    {
        var state = step.State;
        if (state.Waiting.Contains(source.Id))
        {
            // Only the head is ever sent from the list, so only its refusal means anything.
            // The resend of an overloaded head is answered by this refusal too, so the head no longer waits for an answer.
            return state.Waiting.Probe == source.Id
                ? ArmWaiting(RemoveUploads(step.With(state with { Waiting = state.Waiting.WithoutProbe(), Sources = state.Sources.Replace(source, source with { Send = SendState.Sent }) }), source.Id), moment)
                : step;
        }
        // A source the server accepted before held a slot, so the limit on newcomers does not apply to it. One it never accepted is a newcomer, however often it was sent.
        if (!source.Accepted && state.Waiting.Count >= state.Settings.WaitingLimit)
        {
            return Without(CloseJob(step, source, QueueFull), source);
        }
        // An accepted source came from the server's own queue, so it is ahead of the ones that waited before the drop.
        var index = source.Accepted ? state.Waiting.Waiters.Count(w => w.Returned) : state.Waiting.Count;
        var cleared = RemoveUploads(step.With(state with { Sources = state.Sources.Replace(source, source with { Send = SendState.Sent }) }), source.Id);
        return ArmWaiting(Enqueue(cleared, source, index, moment, returned: source.Accepted), moment);
    }

    // The timer is the backoff before the head is tried again, or the time left to the first wait bound if that is sooner.
    private static Step ArmWaiting(Step step, Moment moment)
    {
        var state = step.State;
        if (state.Phase != Phase.Open || state.Waiting.Probe is not null || state.Timers.IsArmed<TimerKind.Waiting>())
        {
            return step;
        }
        var expired = ExpireWaiting(step, moment);
        var s = expired.State;
        if (s.Waiting.IsEmpty)
        {
            return expired;
        }
        var delay = BackoffPolicy.Delay(s.Waiting.Attempt, moment.Random, s.Settings);
        foreach (var waiter in s.Waiting.Waiters.Where(w => !IsLive(s, w.Id)))
        {
            var left = waiter.Since + s.Settings.WaitBound - moment.Elapsed;
            delay = left < delay ? left : delay;
        }
        return Arm(expired.With(s with { Waiting = s.Waiting.AttemptCounted() }), delay, new TimerKind.Waiting());
    }

    private static bool IsLive(State state, string id) => state.Sources.FirstOrDefault(s => s.Id == id)?.Source.Options.Live ?? false;

    // A live source waits without a bound, and the head being sent has an answer coming.
    private static Step ExpireWaiting(Step step, Moment moment)
    {
        var expiring = step;
        foreach (var waiter in step.State.Waiting.Waiters)
        {
            var state = expiring.State;
            if (waiter.Id == state.Waiting.Probe || IsLive(state, waiter.Id) || moment.Elapsed - waiter.Since < state.Settings.WaitBound)
            {
                continue;
            }
            var source = state.Sources.First(s => s.Id == waiter.Id);
            var closed = CloseJob(expiring, source, new EyePopException(ErrorKind.CommandRejected, "the source waited too long for room", error: "queue_full"));
            expiring = Without(closed, source);
        }
        return expiring;
    }

    // The head of the list, when nothing else is in the way: it is the only one sent, and not while a source sent again is unanswered.
    private static Step TrySendHead(Step step, Moment moment)
    {
        var state = step.State;
        if (state.Phase != Phase.Open || state.Waiting.IsEmpty || state.Waiting.Probe is not null || state.Sources.Any(s => s.Send == SendState.SentAgain))
        {
            return step;
        }
        var head = state.Sources.First(s => s.Id == state.Waiting.Waiters[0].Id);
        // Cancelled while it was being sent, and the socket dropped before the server answered: it is not sent again.
        if (head.Stopping)
        {
            return TrySendHead(EndStopped(step, head), moment);
        }
        return Start(CancelTimer(step.With(state with { Waiting = state.Waiting.Probing(head.Id) }), new TimerKind.Waiting()), head);
    }

    // The server answered result, or said something about the source: it took it.
    private static Step SourceTaken(Step step, string id, Moment moment)
    {
        var state = step.State;
        if (OpenJob(state, id) is not { } source)
        {
            return step;
        }
        var s = source is { Accepted: true, Send: not SendState.SentAgain }
            ? state
            : state with { Sources = state.Sources.Replace(source, source with { Send = SendState.Sent, Accepted = true }) };
        if (s.Waiting.Probe != id)
        {
            return step.With(s);
        }
        // Progress: the clock of every source still waiting starts again.
        s = s with { Waiting = s.Waiting.Taken(id, moment.Elapsed) };
        return TrySendHead(step.With(s), moment);
    }

    // After every step: a slot freed by a Job that held one sends the head at once. Then the one invariant of the list: with the socket
    // open and sources waiting, either an answer is out (the head, or a source sent again), or the timer is armed, or the head goes now.
    // A handler that forgets a case cannot strand the list, since this is the only place that checks. The wait bound is checked here too.
    private static Step AfterStep(State before, Step after, Moment moment)
    {
        if (after.State.Phase != Phase.Open || after.State.Waiting.IsEmpty)
        {
            return after;
        }
        var freed = after.Outputs.OfType<Output.CloseJob>().Any(c =>
            before.Sources.Any(s => s.Id == c.JobId && s.Accepted) && !before.Waiting.Contains(c.JobId));
        var expired = ExpireWaiting(after, moment);
        var sent = freed ? TrySendHead(expired, moment) : expired;
        var s = sent.State;
        return s.Waiting.Probe is null && !s.Timers.IsArmed<TimerKind.Waiting>() ? TrySendHead(sent, moment) : sent;
    }

    // The server drops the running source and every source it queued; the ones waiting here were never queued there.
    private static Step Preempt(Step step)
    {
        var preempting = step;
        foreach (var waiter in step.State.Waiting.Waiters)
        {
            var source = preempting.State.Sources.First(s => s.Id == waiter.Id);
            if (source.Stopping)
            {
                preempting = EndStopped(preempting, source);
                continue;
            }
            var delivered = preempting.Emit(new Output.Deliver(source.Id, new End(source.Id, EndReason.Preempted)));
            preempting = Without(CloseJob(delivered, source, null), source);
        }
        return CancelTimer(preempting.With(preempting.State with { Waiting = preempting.State.Waiting.AttemptsReset() }), new TimerKind.Waiting());
    }
}
