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
        Assert.Empty(session.State.Timers);
        Assert.True(session.Out.FindIndex(o => o is Output.CancelTimer) < session.Out.FindIndex(o => o is Output.Connect));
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
}
