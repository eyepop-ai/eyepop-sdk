using EyePop.Core;
using EyePop.Protocol;
using Xunit;

namespace EyePop.Tests;

/// <summary>What the state keeps for Status(): reconnects, malformed frames and the last error.</summary>
public class MachineStatusTests
{
    // Reconnects

    [Fact]
    public void Every_attempt_that_follows_a_failure_is_a_reconnect_failed_attempts_included()
    {
        var session = Session.Opened();
        session.SetSource(Session.Url(live: true));

        session.Fail(new Failure.SocketClosed(1001, null));
        Assert.Equal(1, session.State.Reconnects);
        session.Fail(new Failure.Upgrade(null));
        session.Fail(new Failure.Upgrade(503));
        Assert.Equal(3, session.State.Reconnects);

        session.Open();
        Assert.Equal(3, session.State.Reconnects);
    }

    [Fact]
    public void A_terminal_failure_and_an_idle_close_are_not_reconnects()
    {
        var terminal = Session.Opened();
        terminal.SetSource(Session.Url());
        terminal.Fail(new Failure.SocketClosed(1008, "unexpected_bytes"));
        Assert.Equal(0, terminal.State.Reconnects);

        var idle = Session.Opened();
        idle.Fail(new Failure.SocketClosed(1000, "idle"));
        Assert.Equal(0, idle.State.Reconnects);
        Assert.Equal(Phase.Idle, idle.State.Phase);
    }

    [Fact]
    public void A_give_up_that_ends_the_Pipeline_attempt_is_not_a_reconnect_but_one_that_keeps_a_live_source_is()
    {
        var finite = new Session(State.Initial(new Settings(GiveUpAfter: TimeSpan.FromSeconds(100))));
        finite.Feed(new Input.SetSource(Session.Url()));
        finite.Fail(new Failure.Upgrade(null));
        Assert.Equal(1, finite.State.Reconnects);
        finite.Fail(new Failure.Upgrade(null), advanceSeconds: 100);
        Assert.Empty(finite.Of<Output.Connect>());
        Assert.Equal(1, finite.State.Reconnects);

        var live = new Session(State.Initial(new Settings(GiveUpAfter: TimeSpan.FromSeconds(100))));
        live.Feed(new Input.SetSource(Session.Url(live: true)));
        live.Fail(new Failure.Upgrade(null));
        live.Fail(new Failure.Upgrade(null), advanceSeconds: 100);
        Assert.Single(live.Of<Output.Connect>());
        Assert.Equal(2, live.State.Reconnects);
    }

    // Malformed frames

    [Fact]
    public void A_malformed_frame_is_counted_with_its_reason_and_the_socket_stays_open()
    {
        var session = Session.Opened();
        session.SetSource(Session.Url());

        session.Feed(new Input.Malformed(session.State.Epoch, "not json"));
        session.Feed(new Input.Malformed(session.State.Epoch, "missing id"));

        Assert.Empty(session.Out);
        Assert.Equal(2, session.State.Malformed);
        Assert.Equal("missing id", session.State.LastMalformed);
        Assert.Equal(Phase.Open, session.State.Phase);
    }

    [Fact]
    public void A_malformed_frame_after_the_socket_closed_is_not_counted()
    {
        var session = Session.Opened();
        session.Fail(new Failure.SocketClosed(1001, null));

        session.Feed(new Input.Malformed(session.State.Epoch, "late"));

        Assert.Equal(0, session.State.Malformed);
    }

    // The last error is one fold over what the step outputs

    [Fact]
    public void The_cause_of_a_reconnecting_message_is_the_last_error()
    {
        var session = Session.Opened();
        session.SetSource(Session.Url(live: true));

        session.Fail(new Failure.SocketClosed(1001, "going away"));

        Assert.Equal(1001, session.State.LastError!.CloseCode);
    }

    [Fact]
    public void A_reconnect_with_no_job_to_tell_leaves_the_last_error_alone()
    {
        var session = Session.Opened();

        session.Fail(new Failure.SocketClosed(1001, null));

        Assert.Null(session.State.LastError);
    }

    [Fact]
    public void The_error_a_Job_ends_with_is_the_last_error_and_a_normal_end_keeps_it()
    {
        var session = Session.Opened();
        var refused = session.SetSource(Session.Url());
        var finished = session.SetSource(Session.Url());

        session.Heard(new ErrorMessage("queue_full", "no", refused));
        Assert.Equal("queue_full", session.State.LastError!.Error);

        session.Heard(new End(finished, EndReason.Eos));
        Assert.Equal("queue_full", session.State.LastError!.Error);
    }

    [Fact]
    public void A_terminal_failure_is_the_last_error_through_the_Jobs_it_ends()
    {
        var session = Session.Opened();
        session.SetSource(Session.Url());
        session.Feed(new Input.Failed(session.State.Epoch, new Failure.SocketClosed(1008, "credential_expired")));
        session.Fail(new Failure.Exchange(403));

        Assert.Equal(ErrorKind.ExchangeFailed, session.State.LastError!.Kind);
        Assert.Equal(403, session.State.LastError.Status);
        Assert.Equal(Phase.Idle, session.State.Phase);
    }

    [Fact]
    public void The_error_of_a_failed_command_is_the_last_error()
    {
        var session = Session.Opened();
        session.Feed(new Input.Ping());
        var id = session.Issued();

        session.Heard(new ErrorMessage("internal", "oops", id));

        Assert.Equal("internal", session.State.LastError!.Error);
    }

    [Fact]
    public void After_close_a_refused_command_makes_closed_the_last_error()
    {
        var session = Session.Opened();
        session.Feed(new Input.Quit());

        session.Feed(new Input.Ping());

        Assert.Equal(ErrorKind.Closed, session.State.LastError!.Kind);
    }
}
