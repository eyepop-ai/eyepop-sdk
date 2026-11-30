using EyePop.Core;
using EyePop.Protocol;
using Xunit;

namespace EyePop.Tests;

/// <summary>
/// A socket the shell waits on for the liveness window (60 s) is dead. Halfway the step sends a ping of its own. Only time
/// spent waiting for a frame counts: the shell says when it starts with Reading, and any frame stops the clock.
/// </summary>
public class MachineLivenessTests
{
    private static readonly TimerKind Liveness = new TimerKind.Liveness();

    private static bool Armed(Session session) => session.State.Timers.Any(t => t.Kind is TimerKind.Liveness);

    private static bool Pinged(Session session) =>
        session.Sent().Any(m => m["type"]!.GetValue<string>() == "ping" && m["id"]!.GetValue<string>() == "liveness");

    private static TimeSpan LivenessDelay(Session session) =>
        session.Of<Output.StartTimer>().Single(t => session.State.Timers.Any(x => x.Id == t.Id && x.Kind is TimerKind.Liveness)).Delay;

    [Fact]
    public void A_socket_nobody_waits_on_arms_no_timer()
    {
        var session = Session.Opened();

        session.Heard(new Pong("x"));

        Assert.False(Armed(session));
        Assert.Null(session.State.ListeningSince);
    }

    [Fact]
    public void Reading_starts_the_clock_and_arms_one_timer_for_half_the_window()
    {
        var session = Session.Opened();

        session.Reading();

        Assert.Equal(session.Monotonic, session.State.ListeningSince);
        Assert.Equal(TimeSpan.FromSeconds(30), LivenessDelay(session));
        Assert.Single(session.State.Timers);
    }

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
    public void A_frame_stops_the_clock_and_the_next_Reading_starts_it_again_under_the_same_timer()
    {
        var session = Session.Opened().Reading();
        var timer = session.State.Timers.Single().Id;

        session.Heard(new Pong("x"), advanceSeconds: 10);
        Assert.Null(session.State.ListeningSince);

        session.Reading();
        Assert.Equal(session.Monotonic, session.State.ListeningSince);
        Assert.Empty(session.Of<Output.StartTimer>());
        Assert.Equal(timer, session.State.Timers.Single().Id);
    }

    [Fact]
    public void A_malformed_frame_is_a_frame_too()
    {
        var session = Session.Opened().Reading();

        session.Feed(new Input.Malformed(session.State.Epoch, "not json"));

        Assert.Null(session.State.ListeningSince);
    }

    [Fact]
    public void The_timer_looks_again_when_a_frame_moved_the_window_and_pings_once_then_fails_when_it_is_silent()
    {
        var session = Session.Opened().Reading();
        session.Heard(new Pong("x"), advanceSeconds: 10).Reading();

        // 20 s quiet at the first timer: not yet half of the window.
        session.Elapsed(Liveness, advanceSeconds: 20);
        Assert.False(Pinged(session));
        Assert.Equal(TimeSpan.FromSeconds(10), LivenessDelay(session));

        // 30 s quiet: the ping, once, and the timer now waits for the rest of the window.
        session.Elapsed(Liveness, advanceSeconds: 10);
        Assert.True(Pinged(session));
        Assert.Equal(TimeSpan.FromSeconds(30), LivenessDelay(session));
        Assert.True(session.State.Probed);

        // 60 s quiet: dead.
        session.Elapsed(Liveness, advanceSeconds: 30);
        Assert.Empty(session.Of<Output.Send>());
        Assert.Contains(session.Out, o => o is Output.CloseSocket);
        Assert.Equal(Phase.BackingOff, session.State.Phase);
        Assert.Equal(1, session.State.Reconnects);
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
    public void Any_frame_after_the_ping_keeps_the_socket_for_another_window()
    {
        var session = Session.Opened().Reading();
        session.Elapsed(Liveness, advanceSeconds: 30);

        session.Heard(new Pong("liveness"), advanceSeconds: 1).Reading();
        session.Elapsed(Liveness, advanceSeconds: 29);

        Assert.Equal(Phase.Open, session.State.Phase);
        Assert.False(session.State.Probed);
        Assert.Equal(TimeSpan.FromSeconds(1), LivenessDelay(session));
    }

    [Fact]
    public void A_timer_that_finds_nobody_waiting_arms_nothing_more()
    {
        var session = Session.Opened().Reading();
        session.Heard(new Pong("x"), advanceSeconds: 5);

        session.Elapsed(Liveness, advanceSeconds: 25);

        Assert.Empty(session.Out);
        Assert.Empty(session.State.Timers);
    }

    [Fact]
    public void A_frame_at_the_moment_the_window_closes_is_too_late()
    {
        var session = Session.Opened().Reading();
        session.Elapsed(Liveness, advanceSeconds: 30);

        session.Elapsed(Liveness, advanceSeconds: 30);
        var after = session.State;
        session.Heard(new Pong("liveness"));

        Assert.Same(after, session.State);
        Assert.Equal(Phase.BackingOff, session.State.Phase);
    }

    [Fact]
    public void The_window_is_a_setting()
    {
        var session = new Session(State.Initial(new Settings(SilentAfter: TimeSpan.FromSeconds(10))));
        session.Feed(new Input.Ping()).Open();

        session.Reading();

        Assert.Equal(TimeSpan.FromSeconds(5), LivenessDelay(session));
    }

    [Fact]
    public void Leaving_the_open_phase_cancels_the_liveness_timer()
    {
        Session Reading() => Session.Opened().Reading();

        var quit = Reading();
        quit.Feed(new Input.Quit());
        Assert.Empty(quit.State.Timers);

        var reconnect = Reading();
        reconnect.Fail(new Failure.SocketClosed(1001, null), random: 1.0);
        Assert.DoesNotContain(reconnect.State.Timers, t => t.Kind is TimerKind.Liveness);
        Assert.Single(reconnect.Of<Output.CancelTimer>());

        var terminal = Reading();
        terminal.SetSource(Session.Url());
        terminal.Fail(new Failure.SocketClosed(1008, "unexpected_bytes"));
        Assert.Empty(terminal.State.Timers);

        var idle = Reading();
        idle.Fail(new Failure.SocketClosed(1000, "idle"));
        Assert.Empty(idle.State.Timers);
    }

    [Fact]
    public void A_new_socket_starts_with_a_clean_clock()
    {
        var session = Session.Opened().Reading();
        session.Elapsed(Liveness, advanceSeconds: 30);
        session.Fail(new Failure.SocketClosed(1001, null));

        session.Open();

        Assert.Null(session.State.ListeningSince);
        Assert.False(session.State.Probed);
        Assert.Empty(session.State.Timers);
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

    [Fact]
    public void A_wall_clock_that_jumps_forward_does_not_make_a_healthy_socket_silent()
    {
        var session = Session.Opened().Reading();

        // Two minutes on the wall clock, one second on the monotonic one.
        session.JumpWallClock(TimeSpan.FromMinutes(2));
        session.Elapsed(Liveness, advanceSeconds: 1);

        Assert.Equal(Phase.Open, session.State.Phase);
        Assert.False(Pinged(session));
        Assert.Equal(TimeSpan.FromSeconds(29), LivenessDelay(session));
    }

    [Fact]
    public void The_backoff_and_give_up_clocks_are_monotonic_too()
    {
        var session = new Session(State.Initial(new Settings(GiveUpAfter: TimeSpan.FromSeconds(100))));
        session.Feed(new Input.SetSource(Session.Url()));
        session.Fail(new Failure.Upgrade(null));

        session.JumpWallClock(TimeSpan.FromHours(1));
        session.Fail(new Failure.Upgrade(null), advanceSeconds: 1);

        Assert.NotNull(session.ConnectDelay);
        Assert.Empty(session.Of<Output.GoIdle>());
    }
}
