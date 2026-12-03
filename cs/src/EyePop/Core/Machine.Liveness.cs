using EyePop.Protocol;

namespace EyePop.Core;

/// <summary>A socket the shell waits on for too long is dead: see <see cref="Settings.Liveness"/>.</summary>
internal static partial class Machine
{
    // Lazy: one timer covers a socket that is read for as long as it is quiet. A frame costs no timer; the timer
    // looks again when it fires, and a Pipeline nobody reads arms none.
    private static State Listen(State state, Moment moment, List<Output> outputs)
    {
        if (state.ListeningSince is not null)
        {
            return state;
        }
        var s = state with { ListeningSince = moment.Elapsed, Probed = false };
        return s.Timers.Any(t => t.Kind is TimerKind.Liveness)
            ? s
            : Arm(s, s.Settings.Liveness / 2, new TimerKind.Liveness(), outputs);
    }

    private static State Heard(State state) =>
        state.ListeningSince is null && !state.Probed ? state : state with { ListeningSince = null, Probed = false };

    private static State Watch(State state, Moment moment, List<Output> outputs)
    {
        if (state.ListeningSince is not { } since)
        {
            return state;
        }
        var quiet = moment.Elapsed - since;
        var window = state.Settings.Liveness;
        if (quiet >= window)
        {
            return Fail(state, Failure.Silent, moment, outputs);
        }
        var s = state;
        if (!s.Probed && quiet >= window / 2)
        {
            outputs.Add(new Output.Send(FrameCodec.Encode(new Ping("liveness"))));
            s = s with { Probed = true };
        }
        return Arm(s, (s.Probed ? window : window / 2) - quiet, new TimerKind.Liveness(), outputs);
    }
}
