using EyePop.Core;
using EyePop.Protocol;
using Xunit;

namespace EyePop.Tests;

public class MachineLivenessTests
{
    private static readonly TimerKind Liveness = new TimerKind.Liveness();

    private static TimeSpan LivenessDelay(Session session) =>
        session.Of<Output.StartTimer>().Single(t => session.State.Timers.Armed.Any(x => x.Id == t.Id && x.Kind is TimerKind.Liveness)).Delay;

    [Fact]
    public void Reading_again_before_a_frame_changes_nothing()
    {
        var session = Session.Opened().Reading();
        var before = session.State;

        session.Reading(advanceSeconds: 5);

        Assert.Empty(session.Out);
        Assert.Same(before, session.State);
    }

    [Fact]
    public void The_window_is_a_setting()
    {
        var session = new Session(State.Initial(new Settings { Liveness = TimeSpan.FromSeconds(10) }));
        session.Feed(new Input.Ping()).Open();

        session.Reading();

        Assert.Equal(TimeSpan.FromSeconds(5), LivenessDelay(session));
    }

    private static Session ReadingSession() => Session.Opened().Reading();

    [Fact]
    public void A_terminal_failure_cancels_the_liveness_timer()
    {
        var session = ReadingSession();
        session.SetSource(Session.Url());

        session.Fail(new Failure.SocketClosed(1008, "unexpected_bytes"));

        Assert.Empty(session.State.Timers.Armed);
    }

    [Fact]
    public void A_new_socket_starts_with_a_clean_clock()
    {
        var session = Session.Opened().Reading();
        session.Elapsed(Liveness, advanceSeconds: 30);
        session.Fail(new Failure.SocketClosed(1001, null));

        session.Open();

        Assert.Null(session.State.Listening.Since);
        Assert.False(session.State.Listening.Probed);
        Assert.Empty(session.State.Timers.Armed);
    }

    [Fact]
    public void Reading_outside_the_open_phase_is_ignored()
    {
        var session = new Session().Feed(new Input.Ping());
        var before = session.State;

        session.Reading();

        Assert.Empty(session.Out);
        Assert.Same(before, session.State);
    }
}
