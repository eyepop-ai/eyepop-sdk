using EyePop.Protocol;

namespace EyePop.Core;

internal static partial class Machine
{
    // Lazy: one timer covers a quiet socket and looks again when it fires; a frame costs no timer.
    private static Step Listen(Step step, Moment moment)
    {
        var state = step.State;
        if (state.Listening.Since is not null)
        {
            return step;
        }
        var s = state with { Listening = Listening.Started(moment.Elapsed) };
        var listening = step.With(s);
        return s.Timers.IsArmed<TimerKind.Liveness>()
            ? listening
            : Arm(listening, s.Settings.Liveness / 2, new TimerKind.Liveness());
    }

    private static State Heard(State state) =>
        state.Listening == Listening.None ? state : state with { Listening = Listening.None };

    private static Step Watch(Step step, Moment moment)
    {
        var state = step.State;
        if (state.Listening.Since is not { } since)
        {
            return step;
        }
        var quiet = moment.Elapsed - since;
        var window = state.Settings.Liveness;
        if (quiet >= window)
        {
            return Fail(step, Failure.Silent, moment);
        }
        var watching = !state.Listening.Probed && quiet >= window / 2
            ? step.Emit(new Output.Send(FrameCodec.Encode(new Ping("liveness")))).With(state with { Listening = state.Listening.PingSent() })
            : step;
        return Arm(watching, (watching.State.Listening.Probed ? window : window / 2) - quiet, new TimerKind.Liveness());
    }
}
