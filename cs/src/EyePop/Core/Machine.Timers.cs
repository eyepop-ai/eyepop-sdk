using System.Collections.Immutable;
using EyePop.Protocol;

namespace EyePop.Core;

/// <summary>The timers the step arms for the shell: what each is for, and what happens when it runs out.</summary>
internal static partial class Machine
{
    private static State Arm(State state, TimeSpan delay, TimerKind kind, List<Output> outputs)
    {
        outputs.Add(new Output.StartTimer(state.NextTimer, delay));
        return state with { NextTimer = state.NextTimer + 1, Timers = state.Timers.Add(new ArmedTimer(state.NextTimer, kind)) };
    }

    private static State CancelTimer(State state, TimerKind kind, List<Output> outputs)
    {
        if (state.Timers.FirstOrDefault(t => t.Kind == kind) is not { } timer)
        {
            return state;
        }
        outputs.Add(new Output.CancelTimer(timer.Id));
        return state with { Timers = state.Timers.Remove(timer) };
    }

    private static State CancelTimers(State state, List<Output> outputs)
    {
        foreach (var timer in state.Timers)
        {
            outputs.Add(new Output.CancelTimer(timer.Id));
        }
        return state.Timers.IsEmpty ? state : state with { Timers = ImmutableList<ArmedTimer>.Empty };
    }

    // A timer the step cancelled can still elapse: it is gone from the state, so nothing is left to decide.
    private static State Elapse(State state, int id, Moment moment, List<Output> outputs)
    {
        if (state.Timers.FirstOrDefault(t => t.Id == id) is not { } timer)
        {
            return state;
        }
        var s = state with { Timers = state.Timers.Remove(timer) };
        return timer.Kind switch
        {
            TimerKind.Backoff when s.Phase == Phase.BackingOff => EmitConnect(s, moment, outputs),
            TimerKind.Liveness when s.Phase == Phase.Open => Watch(s, moment, outputs),
            TimerKind.Waiting when s.Phase == Phase.Open => TrySendHead(ExpireWaiting(s, moment, outputs), moment, outputs),
            TimerKind.Resend resend when s.Phase == Phase.Open => Resend(s, resend.SourceId, moment, outputs),
            _ => s,
        };
    }
}
