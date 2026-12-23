using EyePop.Core;
using EyePop.Protocol;
using Xunit;

namespace EyePop.Tests;

public class MachineStatusTests
{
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
        session.SetSource(Session.UrlSource());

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
    public void The_error_a_Run_ends_with_is_the_last_error()
    {
        var session = Session.Opened();
        var refused = session.SetSource(Session.UrlSource());

        session.Heard(new ErrorMessage("invalid_request", "no", refused));

        Assert.Equal("invalid_request", session.State.Diagnostics.LastError!.ErrorCode);
    }

    [Fact]
    public void A_normal_end_keeps_the_last_error()
    {
        var session = Session.Opened();
        var refused = session.SetSource(Session.UrlSource());
        var finished = session.SetSource(Session.UrlSource());
        session.Heard(new ErrorMessage("invalid_request", "no", refused));

        session.Heard(new EndMessage(finished, EndMessageReason.Eos));

        Assert.Equal("invalid_request", session.State.Diagnostics.LastError!.ErrorCode);
    }

    [Fact]
    public void A_terminal_failure_is_the_last_error_through_the_Runs_it_ends()
    {
        var session = Session.Opened();
        session.SetSource(Session.UrlSource());
        session.Feed(new Input.Failed(session.State.Epoch, new Failure.SocketClosed(1008, "credential_expired")));
        session.Fail(new Failure.Exchange(403));

        Assert.Equal(ErrorKind.ExchangeFailed, session.State.Diagnostics.LastError!.Kind);
        Assert.Equal(403, session.State.Diagnostics.LastError.Status);
        Assert.Equal(Phase.Idle, session.State.Phase);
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
