using EyePop.Core;
using EyePop.Protocol;
using Xunit;

namespace EyePop.Tests;

/// <summary>
/// How a Job ends is decided once, in the step: the caller's cancel wins, then the failure of the caller's own
/// upload stream, then the cause (an Error). The CloseJob output carries the outcome.
/// </summary>
public class MachineJobEndingTests
{
    private static readonly IOException Broken = new("disk gone");

    // A chunked upload whose first read is in flight.
    private static (Session, string, Output.ReadUpload) Reading()
    {
        var session = Session.Opened();
        var id = session.SetSource(Session.UploadOf(UploadContent.FromStream(() => new MemoryStream())));
        session.Heard(new Send(id, 100));
        return (session, id, Assert.Single(session.Of<Output.ReadUpload>()));
    }

    private static void Cancelled(Session session, string id) => session.Feed(new Input.StopSource(id));

    private static void AssertStopped(Session session, string id, Exception? error)
    {
        Assert.Equal(EndReason.Stopped, ((End)session.Of<Output.Deliver>().Single(d => d.Message is End).Message).Reason);
        var closed = Assert.Single(session.Of<Output.CloseJob>());
        Assert.Equal(id, closed.JobId);
        Assert.Same(error, closed.Error);
    }

    [Fact]
    public void A_stream_failure_stops_the_source_on_the_wire_and_ends_its_Job_with_that_failure_when_the_server_ends_it()
    {
        var (session, id, read) = Reading();

        session.Feed(Session.UploadFailed(read, Broken));

        Assert.Equal("stopSource", Assert.Single(session.Sent())["type"]!.GetValue<string>());
        Assert.Empty(session.Of<Output.CloseJob>());
        Assert.Empty(session.State.Uploads);

        session.Heard(new End(id, EndReason.Stopped));
        Assert.Same(Broken, Assert.Single(session.Of<Output.CloseJob>()).Error);
    }

    [Fact]
    public void A_stream_failure_that_the_server_answers_with_an_error_still_ends_the_Job_with_that_failure()
    {
        var (session, id, read) = Reading();
        session.Feed(Session.UploadFailed(read, Broken));

        session.Heard(new ErrorMessage("no_such_source", "gone", id));

        AssertStopped(session, id, Broken);
    }

    [Fact]
    public void A_stream_failure_wins_over_the_cause_that_ends_the_Job()
    {
        var (session, id, read) = Reading();
        session.Feed(Session.UploadFailed(read, Broken));

        session.Fail(new Failure.Exchange(401));

        AssertStopped(session, id, Broken);
    }

    [Fact]
    public void A_stream_failure_ends_the_Job_with_that_failure_when_the_source_is_not_sent_again_after_a_reconnect()
    {
        var (session, id, read) = Reading();
        session.Feed(Session.UploadFailed(read, Broken));

        session.Fail(new Failure.SocketClosed(1001, null));
        session.Open();

        AssertStopped(session, id, Broken);
    }

    [Fact]
    public void A_stream_failure_still_ends_the_Job_with_that_failure_when_the_Pipeline_is_closed()
    {
        var (session, _, read) = Reading();
        session.Feed(Session.UploadFailed(read, Broken));

        session.Feed(new Input.Quit());

        Assert.Same(Broken, Assert.Single(session.Of<Output.CloseJob>()).Error);
    }

    [Fact]
    public void A_cancel_after_a_stream_failure_wins()
    {
        var (session, id, read) = Reading();
        session.Feed(Session.UploadFailed(read, Broken));

        Cancelled(session, id);
        Assert.Empty(session.Out);
        session.Heard(new End(id, EndReason.Stopped));

        Assert.Null(Assert.Single(session.Of<Output.CloseJob>()).Error);
    }

    [Fact]
    public void A_cancel_after_a_stream_failure_wins_over_the_cause_too()
    {
        var (session, id, read) = Reading();
        session.Feed(Session.UploadFailed(read, Broken));
        Cancelled(session, id);

        session.Fail(new Failure.Exchange(401));

        AssertStopped(session, id, null);
    }

    [Fact]
    public void A_stream_failure_after_a_cancel_is_dropped_and_the_cancel_wins()
    {
        var (session, id, read) = Reading();
        Cancelled(session, id);

        session.Feed(Session.UploadFailed(read, Broken));
        Assert.Empty(session.Out);
        session.Heard(new End(id, EndReason.Stopped));

        Assert.Null(Assert.Single(session.Of<Output.CloseJob>()).Error);
    }

    [Fact]
    public void A_cancel_wins_over_the_cause()
    {
        var session = Session.Opened();
        var id = session.SetSource(Session.Url());
        Cancelled(session, id);

        session.Fail(new Failure.Exchange(401));

        AssertStopped(session, id, null);
    }

    [Fact]
    public void Without_a_cancel_or_a_stream_failure_the_cause_ends_the_Job()
    {
        var session = Session.Opened();
        var id = session.SetSource(Session.Url());

        session.Fail(new Failure.Exchange(401));

        var closed = Assert.Single(session.Of<Output.CloseJob>());
        Assert.Equal(id, closed.JobId);
        Assert.Equal(ErrorKind.ExchangeFailed, Assert.IsType<EyePopException>(closed.Error).Kind);
    }

    [Fact]
    public void A_stream_failure_from_an_earlier_socket_is_dropped()
    {
        var (session, id, read) = Reading();
        session.Fail(new Failure.SocketClosed(1001, null));
        session.Open();
        session.Out.Clear();

        session.Feed(Session.UploadFailed(read, Broken));

        Assert.Empty(session.Out);
        Assert.False(session.State.Sources.Single(s => s.Id == id).Stopping);
    }

    [Fact]
    public void A_stream_failure_of_a_read_of_an_earlier_send_of_the_source_is_dropped()
    {
        var (session, id, stale) = Reading();
        session.Heard(new ErrorMessage("overloaded", "busy", id));
        session.Elapsed(new TimerKind.Resend(id));
        session.Heard(new Send(id, 100));
        var fresh = Assert.Single(session.Of<Output.ReadUpload>());
        Assert.NotEqual(stale.Token, fresh.Token);

        session.Feed(Session.UploadFailed(stale, Broken));
        Assert.Empty(session.Out);

        session.Feed(Session.UploadFailed(fresh, Broken));
        Assert.Equal("stopSource", Assert.Single(session.Sent())["type"]!.GetValue<string>());
    }

    [Fact]
    public void A_stream_failure_is_never_the_last_error_even_when_it_is_an_EyePopException()
    {
        var (session, id, read) = Reading();
        var callers = new EyePopException(ErrorKind.ConnectionFailed, "the caller's own pipeline failed");
        var before = session.State.LastError;
        session.Feed(Session.UploadFailed(read, callers));

        session.Heard(new End(id, EndReason.Stopped));

        Assert.Same(callers, Assert.Single(session.Of<Output.CloseJob>()).Error);
        Assert.Same(before, session.State.LastError);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void The_end_a_stopping_Job_receives_is_stopped_whatever_the_server_ended_it_with(bool cancelled)
    {
        var (session, id, read) = Reading();
        if (cancelled)
        {
            Cancelled(session, id);
        }
        else
        {
            session.Feed(Session.UploadFailed(read, Broken));
        }

        session.Heard(new End(id, EndReason.Error, "server boom"));

        AssertStopped(session, id, cancelled ? null : Broken);
    }

    [Fact]
    public void A_stream_failed_source_met_by_the_give_up_limit_ends_with_the_failure()
    {
        var (session, id, read) = Reading();
        session.SetSource(Session.Url(live: true));
        session.Feed(Session.UploadFailed(read, Broken));
        session.Fail(new Failure.SocketClosed(1001, null));

        session.Fail(new Failure.Upgrade(null), advanceSeconds: 15 * 60);

        AssertStopped(session, id, Broken);
    }

    [Fact]
    public void A_whole_read_that_fails_has_sent_nothing_so_its_Job_ends_at_once_and_nothing_is_sent()
    {
        var session = Session.Opened();
        var id = session.SetSource(Session.UploadOf(UploadContent.FromStream(() => new MemoryStream(), 10)));
        var read = Assert.Single(session.Of<Output.ReadUpload>());
        Assert.True(read.Whole);

        session.Feed(Session.UploadFailed(read, Broken));

        Assert.Empty(session.Of<Output.Send>());
        AssertStopped(session, id, Broken);
        Assert.Empty(session.State.Sources);
    }

    [Fact]
    public void Cancelling_a_whole_read_before_it_is_sent_ends_the_Job_stopped_at_once_and_a_late_read_is_ignored()
    {
        var session = Session.Opened();
        var id = session.SetSource(Session.UploadOf(UploadContent.FromStream(() => new MemoryStream(), 10)));
        var read = Assert.Single(session.Of<Output.ReadUpload>());
        Assert.True(read.Whole);

        Cancelled(session, id);

        Assert.Empty(session.Of<Output.Send>());
        AssertStopped(session, id, null);
        Assert.Empty(session.State.Sources);
        Assert.Empty(session.State.Uploads);

        session.Feed(Session.Reply(read, new byte[10], last: true));

        Assert.Empty(session.Of<Output.Send>());
        Assert.Empty(session.Of<Output.CloseJob>());
    }
}
