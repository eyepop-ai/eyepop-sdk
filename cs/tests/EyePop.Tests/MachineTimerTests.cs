using EyePop.Core;
using EyePop.Protocol;
using Xunit;

namespace EyePop.Tests;

public class MachineTimerTests
{
    private static (Session Session, string Id) WaitingToResend()
    {
        var session = Session.Opened();
        var id = session.SetSource(Session.UrlSource());
        session.Heard(new ErrorMessage("overloaded", "busy", id));
        return (session, id);
    }

    [Fact]
    public void A_timer_gets_an_id_of_its_own_and_is_forgotten_when_it_elapses()
    {
        var (session, id) = WaitingToResend();
        var first = Assert.Single(session.State.Timers.Armed);

        session.Elapsed(new TimerKind.Resend(id));
        var second = session.Heard(new ErrorMessage("overloaded", "busy", id)).State.Timers.Armed.Single();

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

    [Theory]
    [InlineData("resend", "quit")]
    [InlineData("resend", "terminal failure")]
    [InlineData("liveness", "terminal failure")]
    public void Quit_or_a_terminal_failure_cancels_the_timer(string timerOf, string ending)
    {
        Session session;
        if (timerOf == "resend")
        {
            session = WaitingToResend().Session;
        }
        else
        {
            session = Session.Opened().Reading();
            session.SetSource(Session.UrlSource());
        }
        var timer = session.State.Timers.Armed.Single().Id;

        if (ending == "quit") session.Feed(new Input.Quit());
        else session.Fail(new Failure.SocketClosed(1008, "unexpected_bytes"));

        Assert.Equal(timer, Assert.Single(session.Of<Output.CancelTimer>()).Id);
        Assert.Empty(session.State.Timers.Armed);
    }

    private static Session BackingOff(double random = 1.0)
    {
        var session = Session.Opened();
        session.SetSource(Session.UrlSource(live: true));
        session.Fail(new Failure.SocketClosed(1001, null), random: random);
        return session;
    }

    [Fact]
    public void Quit_while_backing_off_cancels_the_timer_and_its_late_run_out_connects_nothing()
    {
        var session = BackingOff();
        var timer = session.State.Timers.Armed.Single().Id;

        session.Feed(new Input.Quit());

        Assert.Equal(timer, Assert.Single(session.Of<Output.CancelTimer>()).Id);
        Assert.Single(session.Of<Output.GoIdle>());
        Assert.Empty(session.State.Timers.Armed);

        session.Feed(new Input.Elapsed(timer));

        Assert.Empty(session.Out);
        Assert.Equal(Phase.Closed, session.State.Phase);
    }

    [Fact]
    public void A_backoff_that_elapses_twice_asks_for_one_connect()
    {
        var session = BackingOff();
        var timer = session.State.Timers.Armed.Single().Id;
        session.Feed(new Input.Elapsed(timer));
        Assert.Single(session.Of<Output.Connect>());

        session.Feed(new Input.Elapsed(timer));

        Assert.Empty(session.Out);
    }

    [Fact]
    public void A_failure_or_an_opened_socket_reported_while_backing_off_changes_nothing()
    {
        var session = BackingOff();
        var before = session.State;

        session.Feed(new Input.Failed(before.Epoch, new Failure.Upgrade(null)));

        Assert.Empty(session.Out);
        Assert.Same(before, session.State);

        session.Feed(new Input.Opened(before.Epoch));

        Assert.Empty(session.Out);
        Assert.Same(before, session.State);
    }
}
