using EyePop.Core;
using EyePop.Protocol;
using Xunit;
using static EyePop.Tests.SupervisedSessions;

namespace EyePop.Tests;

/// <summary>The healthy time and the give-up window: when a finite source ends for a server that keeps failing, and how cancelled sources end.</summary>
public class SupervisionGiveUpTests
{
    [Fact]
    public void A_finite_source_the_server_keeps_refusing_as_overloaded_ends_after_the_give_up_window()
    {
        var session = Session.Opened();
        var id = session.SetSource(Session.Url());
        var live = session.SetSource(Session.Url(live: true));

        for (var i = 0; i < 60 && !session.Of<Output.CloseJob>().Any(); i++)
        {
            session.Heard(new ErrorMessage("overloaded", "busy", id), advanceSeconds: 1, random: 1.0);
            if (session.Of<Output.StartTimer>().SingleOrDefault() is { } resend)
            {
                session.Feed(new Input.Elapsed(resend.Id), advanceSeconds: resend.Delay.TotalSeconds);
            }
        }

        var closed = Assert.Single(session.Of<Output.CloseJob>());
        Assert.Equal(id, closed.JobId);
        Assert.Equal(ErrorKind.CommandRejected, closed.Cause().Kind);
        Assert.Equal("overloaded", closed.Cause().Error);
        Assert.Equal(live, Assert.Single(session.State.Sources).Id);
    }

    [Fact]
    public void A_socket_that_opens_and_fails_again_and_again_still_reaches_the_give_up_limit()
    {
        var session = Session.Opened();
        var id = session.SetSource(Session.Url());

        for (var i = 0; i < 60 && !session.Of<Output.CloseJob>().Any(); i++)
        {
            session.Fail(new Failure.SocketClosed(1001, null), advanceSeconds: 5, random: 1.0);
            if (!session.Of<Output.CloseJob>().Any())
            {
                session.Open(advanceSeconds: 54);
            }
        }

        Assert.Equal(id, Assert.Single(session.Of<Output.CloseJob>()).JobId);
    }

    [Fact]
    public void A_socket_healthy_for_30_seconds_starts_the_give_up_clock_again()
    {
        var session = Session.Opened();
        session.SetSource(Session.Url());
        session.Fail(new Failure.SocketClosed(1001, null));
        session.Open();

        session.Fail(new Failure.SocketClosed(1001, null), advanceSeconds: 16 * 60);

        Assert.Empty(session.Of<Output.CloseJob>());
    }

    [Fact]
    public void Cancelling_a_source_that_waits_to_be_sent_again_does_not_leave_the_healthy_clock_stopped()
    {
        var session = Session.Opened();
        var cancelled = session.SetSource(Session.Url());
        var other = session.SetSource(Session.Url());
        session.Heard(new ErrorMessage("overloaded", "busy", cancelled), advanceSeconds: 1, random: 1.0);
        session.Feed(new Input.StopSource(cancelled));

        session.Fail(new Failure.SocketClosed(1001, null), advanceSeconds: 16 * 60, random: 1.0);

        Assert.DoesNotContain(session.Of<Output.CloseJob>(), c => c.JobId == other);
        Assert.Equal(TimeSpan.FromSeconds(1), session.ConnectDelay);
    }

    [Fact]
    public void A_resend_that_went_out_starts_the_healthy_time()
    {
        var session = Session.Opened();
        var id = session.SetSource(Session.Url());
        session.Heard(new ErrorMessage("overloaded", "busy", id), advanceSeconds: 1, random: 1.0);
        session.Elapsed(new TimerKind.Resend(id), advanceSeconds: 1);

        session.Fail(new Failure.SocketClosed(1001, null), advanceSeconds: 31, random: 1.0);

        Assert.Equal(TimeSpan.FromSeconds(1), session.ConnectDelay);
    }

    [Fact]
    public void The_wait_for_a_resend_is_not_healthy_time()
    {
        var session = Session.Opened();
        var a = session.SetSource(Session.Url());
        var b = session.SetSource(Session.Url());
        session.Heard(new ErrorMessage("overloaded", "busy", a), advanceSeconds: 40, random: 1.0);
        Assert.Equal(TimeSpan.FromSeconds(1), session.Of<Output.StartTimer>().Single().Delay);

        session.Heard(new ErrorMessage("overloaded", "busy", b), advanceSeconds: 1, random: 1.0);

        Assert.Equal(TimeSpan.FromSeconds(2), session.Of<Output.StartTimer>().Single().Delay);
    }

    [Fact]
    public void A_cancelled_finite_source_met_by_the_give_up_limit_ends_stopped_not_with_the_error()
    {
        var session = Session.Opened();
        var cancelled = session.SetSource(Session.Url());
        session.SetSource(Session.Url(live: true));
        session.Feed(new Input.StopSource(cancelled));
        session.Fail(new Failure.SocketClosed(1001, null));

        session.Fail(new Failure.Upgrade(null), advanceSeconds: 15 * 60);

        Assert.Equal(EndReason.Stopped, session.EndReason());
        var closed = Assert.Single(session.Of<Output.CloseJob>());
        Assert.Equal(cancelled, closed.JobId);
        Assert.Null(closed.Error);
    }

    [Fact]
    public void A_cancelled_finite_source_met_by_a_terminal_failure_ends_stopped_too()
    {
        var session = Session.Opened();
        var cancelled = session.SetSource(Session.Url());
        session.Feed(new Input.StopSource(cancelled));

        session.Fail(new Failure.Exchange(401));

        Assert.Null(Assert.Single(session.Of<Output.CloseJob>()).Error);
    }
}
