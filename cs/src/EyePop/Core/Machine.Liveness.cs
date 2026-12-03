using EyePop.Protocol;

namespace EyePop.Core;

/// <summary>A socket the shell waits on for too long is dead: see <see cref="Settings.Liveness"/>.</summary>
internal static partial class Machine
{
    // Lazy: one timer covers a socket that is read for as long as it is quiet. A frame costs no timer; the timer
    // looks again when it fires, and a Pipeline nobody reads arms none.
    private static Step Listen(Step step, Moment moment)
    {
        var state = step.State;
        if (state.ListeningSince is not null)
        {
            return step;
        }
        var s = state with { ListeningSince = moment.Elapsed, Probed = false };
        var listening = step.With(s);
        return s.Timers.Any(t => t.Kind is TimerKind.Liveness)
            ? listening
            : Arm(listening, s.Settings.Liveness / 2, new TimerKind.Liveness());
    }

    private static State Heard(State state) =>
        state.ListeningSince is null && !state.Probed ? state : state with { ListeningSince = null, Probed = false };

    private static Step Watch(Step step, Moment moment)
    {
        var state = step.State;
        if (state.ListeningSince is not { } since)
        {
            return step;
        }
        var quiet = moment.Elapsed - since;
        var window = state.Settings.Liveness;
        if (quiet >= window)
        {
            return Fail(step, Failure.Silent, moment);
        }
        var watching = !state.Probed && quiet >= window / 2
            ? step.Emit(new Output.Send(FrameCodec.Encode(new Ping("liveness")))).With(state with { Probed = true })
            : step;
        return Arm(watching, (watching.State.Probed ? window : window / 2) - quiet, new TimerKind.Liveness());
    }
}
