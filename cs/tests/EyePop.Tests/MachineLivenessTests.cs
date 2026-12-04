using EyePop.Core;
using EyePop.Protocol;
using Xunit;

namespace EyePop.Tests;

/// <summary>
/// A socket the shell waits on for the liveness window (<see cref="Settings.Liveness"/>) is dead. Halfway the step sends a ping of its own. Only time
/// spent waiting for a frame counts: the shell says when it starts with Reading, and any frame stops the clock.
/// </summary>
public class MachineLivenessTests
{
    private static readonly TimerKind Liveness = new TimerKind.Liveness();

    private static bool Pinged(Session session) =>
        session.Sent().Any(m => m["type"]!.GetValue<string>() == "ping" && m["id"]!.GetValue<string>() == "liveness");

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
    public void A_malformed_frame_is_a_frame_too()
    {
        var session = Session.Opened().Reading();

        session.Feed(new Input.Malformed(session.State.Epoch, "not json"));

        Assert.Null(session.State.Listening.Since);
    }

    [Fact]
    public void The_ping_is_sent_once_however_late_the_timer_looks()
    {
        var session = Session.Opened().Reading();
        session.Elapsed(Liveness, advanceSeconds: 30);
        Assert.True(Pinged(session));

        session.Elapsed(Liveness, advanceSeconds: 15);

        Assert.False(Pinged(session));
        Assert.Equal(TimeSpan.FromSeconds(15), LivenessDelay(session));
    }

    [Fact]
    public void A_timer_that_finds_nobody_waiting_arms_nothing_more()
    {
        var session = Session.Opened().Reading();
        session.Heard(new Pong("x"), advanceSeconds: 5);

        session.Elapsed(Liveness, advanceSeconds: 25);

        Assert.Empty(session.Out);
        Assert.Empty(session.State.Timers.Armed);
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
    public void Quit_cancels_the_liveness_timer()
    {
        var session = ReadingSession();

        session.Feed(new Input.Quit());

        Assert.Empty(session.State.Timers.Armed);
    }

    [Fact]
    public void A_reconnect_cancels_the_liveness_timer()
    {
        var session = ReadingSession();

        session.Fail(new Failure.SocketClosed(1001, null), random: 1.0);

        Assert.DoesNotContain(session.State.Timers.Armed, t => t.Kind is TimerKind.Liveness);
        Assert.Single(session.Of<Output.CancelTimer>());
    }

    [Fact]
    public void A_terminal_failure_cancels_the_liveness_timer()
    {
        var session = ReadingSession();
        session.SetSource(Session.Url());

        session.Fail(new Failure.SocketClosed(1008, "unexpected_bytes"));

        Assert.Empty(session.State.Timers.Armed);
    }

    [Fact]
    public void Going_idle_cancels_the_liveness_timer()
    {
        var session = ReadingSession();

        session.Fail(new Failure.SocketClosed(1000, "idle"));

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
