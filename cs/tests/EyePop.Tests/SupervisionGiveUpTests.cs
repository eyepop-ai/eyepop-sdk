using EyePop.Core;
using EyePop.Protocol;
using Xunit;
using static EyePop.Tests.SupervisedSessions;

namespace EyePop.Tests;

public class SupervisionGiveUpTests
{
    [Fact]
    public void A_socket_that_opens_and_fails_again_and_again_still_reaches_the_give_up_limit()
    {
        var session = Session.Opened();
        var id = session.SetSource(Session.UrlSource());

        for (var i = 0; i < 60 && !session.Of<Output.CloseRun>().Any(); i++)
        {
            session.Fail(new Failure.SocketClosed(1001, null), advanceSeconds: 5, random: 1.0);
            if (!session.Of<Output.CloseRun>().Any())
            {
                session.Open(advanceSeconds: 54);
            }
        }

        Assert.Equal(id, Assert.Single(session.Of<Output.CloseRun>()).RunId);
    }

    [Fact]
    public void A_socket_healthy_for_30_seconds_starts_the_give_up_clock_again()
    {
        var session = Session.Opened();
        session.SetSource(Session.UrlSource());
        session.Fail(new Failure.SocketClosed(1001, null));
        session.Open();

        session.Fail(new Failure.SocketClosed(1001, null), advanceSeconds: 16 * 60);

        Assert.Empty(session.Of<Output.CloseRun>());
    }

    [Fact]
    public void The_wait_for_a_resend_is_not_healthy_time()
    {
        var session = Session.Opened();
        var a = session.SetSource(Session.UrlSource());
        var b = session.SetSource(Session.UrlSource());
        session.Heard(new ErrorMessage("overloaded", "busy", a), advanceSeconds: 40, random: 1.0);
        Assert.Equal(TimeSpan.FromSeconds(1), session.Of<Output.StartTimer>().Single().Delay);

        session.Heard(new ErrorMessage("overloaded", "busy", b), advanceSeconds: 1, random: 1.0);

        Assert.Equal(TimeSpan.FromSeconds(2), session.Of<Output.StartTimer>().Single().Delay);
    }

    [Fact]
    public void A_cancelled_finite_source_met_by_the_give_up_limit_ends_stopped_not_with_the_error()
    {
        var session = Session.Opened();
        var cancelled = session.SetSource(Session.UrlSource());
        session.SetSource(Session.UrlSource(live: true));
        session.Feed(new Input.StopSource(cancelled));
        session.Fail(new Failure.SocketClosed(1001, null));

        session.Fail(new Failure.Upgrade(null), advanceSeconds: 15 * 60);

        Assert.Equal(EndMessageReason.Stopped, session.EndReason());
        var closed = Assert.Single(session.Of<Output.CloseRun>());
        Assert.Equal(cancelled, closed.RunId);
        Assert.Null(closed.Error);
    }
}
