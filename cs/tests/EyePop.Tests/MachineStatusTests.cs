using EyePop.Core;
using EyePop.Protocol;
using Xunit;

namespace EyePop.Tests;

/// <summary>What the state keeps for Status(): reconnects, malformed frames and the last error.</summary>
public class MachineStatusTests
{
    [Fact]
    public void A_terminal_failure_is_not_a_reconnect()
    {
        var session = Session.Opened();
        session.SetSource(Session.Url());

        session.Fail(new Failure.SocketClosed(1008, "unexpected_bytes"));

        Assert.Equal(0, session.State.Diagnostics.Reconnects);
    }

    [Fact]
    public void An_idle_close_is_not_a_reconnect()
    {
        var session = Session.Opened();

        session.Fail(new Failure.SocketClosed(1000, "idle"));

        Assert.Equal(0, session.State.Diagnostics.Reconnects);
        Assert.Equal(Phase.Idle, session.State.Phase);
    }

    [Fact]
    public void A_malformed_frame_is_counted_with_its_reason_and_the_socket_stays_open()
    {
        var session = Session.Opened();
        session.SetSource(Session.Url());

        session.Feed(new Input.Malformed(session.State.Epoch, "not json"));
        session.Feed(new Input.Malformed(session.State.Epoch, "missing id"));

        Assert.Empty(session.Out);
        Assert.Equal(2, session.State.Diagnostics.Malformed);
        Assert.Equal("missing id", session.State.Diagnostics.LastMalformed);
        Assert.Equal(Phase.Open, session.State.Phase);
    }

    [Fact]
    public void A_malformed_frame_after_the_socket_closed_is_not_counted()
    {
        var session = Session.Opened();
        session.Fail(new Failure.SocketClosed(1001, null));

        session.Feed(new Input.Malformed(session.State.Epoch, "late"));

        Assert.Equal(0, session.State.Diagnostics.Malformed);
    }

    [Fact]
    public void The_cause_of_a_reconnecting_message_is_the_last_error()
    {
        var session = Session.Opened();
        session.SetSource(Session.Url(live: true));

        session.Fail(new Failure.SocketClosed(1001, "going away"));

        Assert.Equal(1001, session.State.Diagnostics.LastError!.CloseCode);
    }

    [Fact]
    public void A_reconnect_with_no_job_to_tell_still_records_its_cause_as_the_last_error()
    {
        var session = Session.Opened();

        session.Fail(new Failure.SocketClosed(1001, null));

        Assert.Equal(1001, session.State.Diagnostics.LastError!.CloseCode);
    }

    [Fact]
    public void The_error_a_Job_ends_with_is_the_last_error()
    {
        var session = Session.Opened();
        var refused = session.SetSource(Session.Url());

        session.Heard(new ErrorMessage("invalid_request", "no", refused));

        Assert.Equal("invalid_request", session.State.Diagnostics.LastError!.Error);
    }

    [Fact]
    public void A_normal_end_keeps_the_last_error()
    {
        var session = Session.Opened();
        var refused = session.SetSource(Session.Url());
        var finished = session.SetSource(Session.Url());
        session.Heard(new ErrorMessage("invalid_request", "no", refused));

        session.Heard(new End(finished, EndReason.Eos));

        Assert.Equal("invalid_request", session.State.Diagnostics.LastError!.Error);
    }

    [Fact]
    public void A_terminal_failure_is_the_last_error_through_the_Jobs_it_ends()
    {
        var session = Session.Opened();
        session.SetSource(Session.Url());
        session.Feed(new Input.Failed(session.State.Epoch, new Failure.SocketClosed(1008, "credential_expired")));
        session.Fail(new Failure.Exchange(403));

        Assert.Equal(ErrorKind.ExchangeFailed, session.State.Diagnostics.LastError!.Kind);
        Assert.Equal(403, session.State.Diagnostics.LastError.Status);
        Assert.Equal(Phase.Idle, session.State.Phase);
    }

    [Fact]
    public void The_error_of_a_failed_command_is_the_last_error()
    {
        var session = Session.Opened();
        session.Feed(new Input.Ping());
        var id = session.Issued();

        session.Heard(new ErrorMessage("internal", "oops", id));

        Assert.Equal("internal", session.State.Diagnostics.LastError!.Error);
    }

    [Fact]
    public void After_close_a_refused_command_makes_closed_the_last_error()
    {
        var session = Session.Opened();
        session.Feed(new Input.Quit());

        session.Feed(new Input.Ping());

        Assert.Equal(ErrorKind.Closed, session.State.Diagnostics.LastError!.Kind);
    }
}
