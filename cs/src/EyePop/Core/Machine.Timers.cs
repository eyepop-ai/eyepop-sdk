using EyePop.Protocol;

namespace EyePop.Core;

/// <summary>The timers the step arms for the shell: what each is for, and what happens when it runs out.</summary>
internal static partial class Machine
{
    private static Step Arm(Step step, TimeSpan delay, TimerKind kind)
    {
        var state = step.State;
        var (timers, id) = state.Timers.Arm(kind);
        return step.Emit(new Output.StartTimer(id, delay)).With(state with { Timers = timers });
    }

    private static Step CancelTimer(Step step, TimerKind kind)
    {
        var state = step.State;
        if (state.Timers.Armed.FirstOrDefault(t => t.Kind == kind) is not { } timer)
        {
            return step;
        }
        return step.Emit(new Output.CancelTimer(timer.Id)).With(state with { Timers = state.Timers.Without(timer) });
    }

    private static Step CancelTimers(Step step)
    {
        var state = step.State;
        var cancelled = state.Timers.Armed.Aggregate(step, (acc, timer) => acc.Emit(new Output.CancelTimer(timer.Id)));
        return state.Timers.Armed.IsEmpty ? cancelled : cancelled.With(state with { Timers = state.Timers.Cleared() });
    }

    // A timer the step cancelled can still elapse: it is gone from the state, so nothing is left to decide.
    private static Step Elapse(Step step, int id, Moment moment)
    {
        var state = step.State;
        if (state.Timers.Armed.FirstOrDefault(t => t.Id == id) is not { } timer)
        {
            return step;
        }
        var elapsed = step.With(state with { Timers = state.Timers.Without(timer) });
        var phase = elapsed.State.Phase;
        return timer.Kind switch
        {
            TimerKind.Backoff when phase == Phase.BackingOff => EmitConnect(elapsed, moment),
            TimerKind.Liveness when phase == Phase.Open => Watch(elapsed, moment),
            TimerKind.Waiting when phase == Phase.Open => TrySendHead(ExpireWaiting(elapsed, moment), moment),
            TimerKind.Resend resend when phase == Phase.Open => Resend(elapsed, resend.SourceId, moment),
            _ => elapsed,
        };
    }
}
