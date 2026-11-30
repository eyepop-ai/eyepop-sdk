using EyePop.Core;
using EyePop.Protocol;
using Xunit;

namespace EyePop.Tests;

/// <summary>The step arms its timers and cancels them itself; the shell only runs them.</summary>
public class MachineTimerTests
{
    private static (Session Session, string Id) WaitingToResend()
    {
        var session = Session.Opened();
        var id = session.SetSource(Session.Url());
        session.Heard(new ErrorMessage("overloaded", "busy", id));
        return (session, id);
    }

    [Fact]
    public void A_timer_gets_an_id_of_its_own_and_is_forgotten_when_it_elapses()
    {
        var (session, id) = WaitingToResend();
        var first = Assert.Single(session.State.Timers);

        session.Elapsed(new TimerKind.Resend(id));
        var second = session.Heard(new ErrorMessage("overloaded", "busy", id)).State.Timers.Single();

        Assert.NotEqual(first.Id, second.Id);
    }

    [Fact]
    public void An_elapsed_for_a_timer_the_state_does_not_hold_changes_nothing()
    {
        var (session, _) = WaitingToResend();
        var before = session.State;

        session.Feed(new Input.Elapsed(999));

        Assert.Empty(session.Out);
        Assert.Same(before, session.State);
    }

    [Fact]
    public void A_reconnect_cancels_the_timer_of_a_source_waiting_to_be_sent_again()
    {
        var (session, _) = WaitingToResend();
        var timer = session.State.Timers.Single().Id;

        session.Fail(new Failure.SocketClosed(1001, null));

        Assert.Equal(timer, Assert.Single(session.Of<Output.CancelTimer>()).Id);
        Assert.Equal(new TimerKind.Backoff(false), Assert.Single(session.State.Timers).Kind);
        Assert.True(session.Out.FindIndex(o => o is Output.CancelTimer) < session.Out.FindIndex(o => o is Output.StartTimer));
    }

    [Fact]
    public void Quit_and_a_terminal_failure_cancel_every_timer()
    {
        var (quit, _) = WaitingToResend();
        var quitTimer = quit.State.Timers.Single().Id;
        quit.Feed(new Input.Quit());
        Assert.Equal(quitTimer, Assert.Single(quit.Of<Output.CancelTimer>()).Id);
        Assert.Empty(quit.State.Timers);

        var (terminal, _) = WaitingToResend();
        var terminalTimer = terminal.State.Timers.Single().Id;
        terminal.Fail(new Failure.SocketClosed(1008, "unexpected_bytes"));
        Assert.Equal(terminalTimer, Assert.Single(terminal.Of<Output.CancelTimer>()).Id);
        Assert.Empty(terminal.State.Timers);
    }

    [Fact]
    public void Cancelling_a_source_that_waits_to_be_sent_again_cancels_its_timer()
    {
        var (session, id) = WaitingToResend();
        var timer = session.State.Timers.Single().Id;

        session.Feed(new Input.StopSource(id));

        Assert.Equal(timer, Assert.Single(session.Of<Output.CancelTimer>()).Id);
        Assert.Empty(session.State.Timers);
    }

    [Fact]
    public void A_timer_cancelled_by_a_reconnect_that_elapses_anyway_does_not_send_the_source_twice()
    {
        var (session, _) = WaitingToResend();
        var timer = session.State.Timers.Single().Id;
        session.Fail(new Failure.SocketClosed(1001, null));
        session.Open();
        var before = session.State;

        session.Feed(new Input.Elapsed(timer));

        Assert.Empty(session.Out);
        Assert.Same(before, session.State);
    }

    // Backing off

    private static Session BackingOff(double random = 1.0)
    {
        var session = Session.Opened();
        session.SetSource(Session.Url(live: true));
        session.Fail(new Failure.SocketClosed(1001, null), random: random);
        return session;
    }

    [Fact]
    public void A_retry_with_a_delay_waits_in_the_BackingOff_phase_and_connects_when_the_timer_elapses()
    {
        var session = BackingOff();
        var wait = Assert.Single(session.Of<Output.StartTimer>());
        Assert.Equal(Phase.BackingOff, session.State.Phase);
        Assert.Equal(TimeSpan.FromSeconds(1), wait.Delay);
        Assert.DoesNotContain(session.Out, o => o is Output.Connect);
        Assert.Equal(new ArmedTimer(wait.Id, new TimerKind.Backoff(false)), Assert.Single(session.State.Timers));

        session.Elapsed(new TimerKind.Backoff(false));

        Assert.Equal(Phase.Connecting, session.State.Phase);
        Assert.Equal(session.State.Epoch, Assert.Single(session.Of<Output.Connect>()).Epoch);
        Assert.Empty(session.State.Timers);
    }

    [Fact]
    public void A_retry_with_no_delay_connects_at_once_and_arms_nothing()
    {
        var session = Session.Opened();
        session.SetSource(Session.Url(live: true));

        session.Fail(new Failure.SocketClosed(1008, "credential_expired"));

        Assert.Equal(Phase.Connecting, session.State.Phase);
        Assert.Single(session.Of<Output.Connect>());
        Assert.Empty(session.Of<Output.StartTimer>());
        Assert.Empty(session.State.Timers);
    }

    [Fact]
    public void The_backoff_remembers_whether_the_key_is_exchanged_again()
    {
        var session = Session.Opened();
        session.SetSource(Session.Url(live: true));
        session.Fail(new Failure.SocketClosed(1008, "credential_expired"));
        session.Open();

        session.Fail(new Failure.SocketClosed(1008, "credential_expired"), advanceSeconds: 2, random: 1.0);
        session.Elapsed(new TimerKind.Backoff(true));

        Assert.True(Assert.Single(session.Of<Output.Connect>()).ForceExchange);
    }

    [Fact]
    public void Quit_while_backing_off_cancels_the_timer_and_a_late_elapse_connects_nothing()
    {
        var session = BackingOff();
        var timer = session.State.Timers.Single().Id;

        session.Feed(new Input.Quit());

        Assert.Equal(timer, Assert.Single(session.Of<Output.CancelTimer>()).Id);
        Assert.Single(session.Of<Output.GoIdle>());
        Assert.Empty(session.State.Timers);

        session.Feed(new Input.Elapsed(timer));
        Assert.Empty(session.Out);
        Assert.Equal(Phase.Closed, session.State.Phase);
    }

    [Fact]
    public void A_backoff_that_elapses_twice_asks_for_one_connect()
    {
        var session = BackingOff();
        var timer = session.State.Timers.Single().Id;
        session.Feed(new Input.Elapsed(timer));
        Assert.Single(session.Of<Output.Connect>());

        session.Feed(new Input.Elapsed(timer));

        Assert.Empty(session.Out);
    }

    [Fact]
    public void A_command_while_backing_off_waits_and_asks_for_no_second_connect()
    {
        var session = BackingOff();

        session.Feed(new Input.Ping());

        Assert.All(session.Out, o => Assert.IsType<Output.Issued>(o));
        Assert.Equal(Phase.BackingOff, session.State.Phase);
    }

    [Fact]
    public void A_failure_reported_while_backing_off_changes_nothing()
    {
        var session = BackingOff();
        var before = session.State;

        session.Feed(new Input.Failed(before.Epoch, new Failure.Upgrade(null)));

        Assert.Empty(session.Out);
        Assert.Same(before, session.State);
    }

    [Fact]
    public void A_socket_that_opens_while_backing_off_is_not_accepted()
    {
        var session = BackingOff();
        var before = session.State;

        session.Feed(new Input.Opened(before.Epoch));

        Assert.Empty(session.Out);
        Assert.Same(before, session.State);
    }
}
