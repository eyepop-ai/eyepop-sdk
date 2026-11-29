using EyePop.Core;
using EyePop.Protocol;
using Xunit;

namespace EyePop.Tests;

/// <summary>Edges of the pure step: exact boundaries, ids that match nothing, and what is left behind after a failure.</summary>
public class MachineEdgeTests
{
    private static readonly Pop AnotherPop = new(new PopComponent[] { new RawComponent("source") });

    private static Session FirstPopRefused()
    {
        var session = new Session().Feed(new Input.SetPop(AnotherPop));
        var refusedId = session.Issued();
        session.Feed(new Input.Opened());
        session.Feed(new ErrorMessage("pop_invalid", "no such ability", refusedId));
        return session;
    }

    [Fact]
    public void When_the_first_pop_is_refused_other_commands_fail_with_that_error_but_a_new_setPop_goes_out()
    {
        var session = FirstPopRefused();

        session.Feed(new Input.Ping());
        var failed = Assert.Single(session.Of<Output.CommandFailed>());
        Assert.Equal("pop_invalid", failed.Error.Error);
        Assert.Empty(session.Sent());

        session.Feed(new Input.SetPop(AnotherPop));
        var retry = Assert.Single(session.Sent());
        Assert.Equal("setPop", retry["type"]!.GetValue<string>());
        Assert.Empty(session.Of<Output.CommandFailed>());
    }

    [Fact]
    public void Commands_go_out_again_as_soon_as_a_new_setPop_is_issued_after_a_refusal()
    {
        var session = FirstPopRefused();
        session.Feed(new Input.SetPop(AnotherPop));

        session.Feed(new Input.Ping());

        Assert.Equal("ping", Assert.Single(session.Sent())["type"]!.GetValue<string>());
    }

    [Fact]
    public void A_refused_setPop_after_a_pop_applied_does_not_block_other_commands()
    {
        var session = Session.Opened();
        session.Feed(new Input.SetPop(AnotherPop));
        session.Feed(new ErrorMessage("pop_invalid", "no", session.Issued()));

        session.Feed(new Input.Ping());

        Assert.Equal("ping", Assert.Single(session.Sent())["type"]!.GetValue<string>());
    }

    [Fact]
    public void A_source_opened_after_the_first_pop_was_refused_is_closed_with_that_error()
    {
        var session = FirstPopRefused();

        var id = session.SetSource(Session.Url());

        var closed = Assert.Single(session.Of<Output.CloseJob>());
        Assert.Equal(id, closed.JobId);
        Assert.Equal("pop_invalid", closed.Error!.Error);
        Assert.Empty(session.State.Sources);
    }

    [Fact]
    public void The_server_stopping_the_pipeline_while_a_setPop_is_pending_fails_it_and_a_ping_does_not_hide_it()
    {
        var session = Session.Opened();
        session.Feed(new Input.Ping());
        var ping = session.Issued();
        session.Feed(new Input.SetPop(AnotherPop));
        var setPop = session.Issued();

        session.Feed(new Failure.SocketClosed(1011, "pipeline_stopped"));

        var failed = Assert.Single(session.Of<Output.CommandFailed>());
        Assert.Equal(setPop, failed.CommandId);
        Assert.Contains(session.State.Pending, p => p.Id == ping);
        // The pipeline is not left without a socket: the connect is scheduled.
        Assert.Contains(session.Out, o => o is Output.CloseSocket);
        Assert.Single(session.Of<Output.Connect>());
        // A pop had applied before, so nothing blocks later commands.
        Assert.Null(session.State.PopError);
    }

    [Fact]
    public void Quit_fails_the_commands_still_pending_except_the_setPop_a_reconnect_sent()
    {
        var session = Session.Opened();
        session.Feed(new Failure.SocketClosed(1001, null));
        session.Feed(new Input.Opened());
        Assert.Single(session.State.Pending, p => p.SentByReconnect);
        session.Feed(new Input.Ping());
        var ping = session.Issued();

        session.Feed(new Input.Quit());

        var failed = Assert.Single(session.Of<Output.CommandFailed>());
        Assert.Equal(ping, failed.CommandId);
    }

    [Fact]
    public void A_first_command_from_idle_connects_at_once_without_forcing_an_exchange()
    {
        var session = new Session();

        session.Feed(new Input.Ping());

        var connect = Assert.Single(session.Of<Output.Connect>());
        Assert.Equal(TimeSpan.Zero, connect.Delay);
        Assert.False(connect.ForceExchange);
    }

    [Fact]
    public void A_source_that_was_sent_again_after_a_delay_gets_its_messages()
    {
        var session = Session.Opened();
        var id = session.SetSource(Session.Url());
        session.Feed(new ErrorMessage("overloaded", "busy", id));
        session.Feed(new Input.ResendDue(id));

        session.Feed(new Dropped(id, 3));

        var delivered = Assert.Single(session.Of<Output.Deliver>());
        Assert.Equal(id, delivered.JobId);
    }

    [Fact]
    public void Stopping_an_id_that_is_not_open_leaves_the_open_source_alone()
    {
        var session = Session.Opened();
        session.SetSource(Session.Url(live: true));
        var before = session.State;

        session.Feed(new Input.StopSource("no-such-id"));

        Assert.Empty(session.Out);
        Assert.Same(before, session.State);
    }

    [Fact]
    public void An_answer_for_another_id_leaves_the_pending_command_alone()
    {
        var session = Session.Opened();
        session.Feed(new Input.Ping());
        var before = session.State;

        session.Feed(new Result("no-such-id"));
        Assert.Empty(session.Out);
        Assert.Same(before, session.State);

        session.Feed(new Pong("no-such-id"));
        Assert.Empty(session.Out);
        Assert.Same(before, session.State);
    }

    [Fact]
    public void Credit_for_another_id_does_not_wake_the_open_upload()
    {
        var session = Session.Opened();
        session.SetSource(Session.UploadOf(Session.Bytes(9 * 1024 * 1024)));
        var before = session.State;

        session.Feed(new Credit("no-such-id", 1000));
        Assert.Empty(session.Out);
        Assert.Same(before, session.State);

        session.Feed(new Send("no-such-id", 1000));
        Assert.Empty(session.Out);
        Assert.Same(before, session.State);
    }

    [Fact]
    public void A_read_answer_from_an_earlier_socket_is_ignored_even_while_a_new_one_is_open()
    {
        var session = Session.Opened();
        session.SetSource(Session.UploadOf(Session.Bytes(9 * 1024 * 1024)));
        var id = session.State.Sources.Single().Id;
        session.Feed(new Send(id, 1000));
        var read = Assert.Single(session.Of<Output.ReadUpload>());
        var before = session.State;
        var stale = new Input.UploadRead(read.Epoch - 1, read.Id, read.Token, read.Member, new byte[1000], false);

        session.Feed(stale);

        Assert.Empty(session.Out);
        Assert.Same(before, session.State);
    }

    [Fact]
    public void A_chunked_upload_of_known_length_never_asks_for_more_than_is_left()
    {
        const int total = 9 * 1024 * 1024;
        var session = Session.Opened();
        var id = session.SetSource(Session.UploadOf(Session.Bytes(total)));
        // More credit than there are bytes: only what is left may bound the final read, checked at the end of the loop.
        session.Feed(new Send(id, total + 5000));
        var read = Assert.Single(session.Of<Output.ReadUpload>());
        Assert.Equal(64 * 1024, read.Count);

        // All but 100 bytes are sent; the next read must ask for exactly those 100.
        var sent = 0;
        while (total - sent > 100)
        {
            var n = (int)Math.Min(read.Count, total - sent - 100);
            sent += n;
            session.Feed(Session.Reply(read, new byte[n], false));
            read = Assert.Single(session.Of<Output.ReadUpload>());
        }

        Assert.Equal(100, read.Count);
    }

    [Fact]
    public void A_finite_source_the_server_keeps_refusing_gives_up_at_exactly_the_give_up_window_and_not_before()
    {
        var settings = new Settings(GiveUpAfter: TimeSpan.FromSeconds(100), HealthyAfter: TimeSpan.FromHours(1));
        var session = new Session(State.Initial(settings));
        session.Feed(new Input.SetSource(Session.Url()));
        var id = session.Issued();
        session.Feed(new Input.Opened());
        session.Feed(new ErrorMessage("overloaded", "busy", id));
        session.Feed(new Input.ResendDue(id));
        session.Feed(new ErrorMessage("overloaded", "busy", id), advanceSeconds: 99);
        Assert.Empty(session.Of<Output.CloseJob>());
        session.Feed(new Input.ResendDue(id));

        session.Feed(new ErrorMessage("overloaded", "busy", id), advanceSeconds: 1);

        Assert.Equal("overloaded", Assert.Single(session.Of<Output.CloseJob>()).Error!.Error);
    }

    [Fact]
    public void A_finite_source_gives_up_on_a_reconnect_at_exactly_the_give_up_window()
    {
        var give = TimeSpan.FromSeconds(100);
        var session = new Session(State.Initial(new Settings(GiveUpAfter: give)));
        session.Feed(new Input.SetSource(Session.Url()));
        session.Feed(new Failure.Upgrade(null), advanceSeconds: 99);
        Assert.NotEmpty(session.Of<Output.Connect>());

        session.Feed(new Failure.Upgrade(null), advanceSeconds: 1);

        Assert.Empty(session.Of<Output.Connect>());
        Assert.Contains(session.Out, o => o is Output.CloseJob { Error: not null });
    }

    [Fact]
    public void A_socket_that_stayed_open_for_exactly_the_healthy_window_starts_the_backoff_again()
    {
        var healthy = TimeSpan.FromSeconds(30);
        var session = new Session(State.Initial(new Settings(Initial: TimeSpan.FromSeconds(1), HealthyAfter: healthy)));
        session.Feed(new Input.Ping());
        session.Feed(new Failure.Upgrade(null));
        session.Feed(new Failure.Upgrade(null));
        session.Feed(new Input.Opened(), advanceSeconds: 5);

        session.Feed(new Failure.SocketClosed(1001, null), advanceSeconds: 30, random: 0.99);

        // Attempt 0 again: the delay is drawn from the initial delay, not the doubled one.
        Assert.True(session.Of<Output.Connect>().Single().Delay <= TimeSpan.FromSeconds(1));
    }

    [Fact]
    public void A_socket_that_stayed_open_a_moment_less_than_the_healthy_window_keeps_its_backoff()
    {
        var healthy = TimeSpan.FromSeconds(30);
        var session = new Session(State.Initial(new Settings(Initial: TimeSpan.FromSeconds(1), HealthyAfter: healthy)));
        session.Feed(new Input.Ping());
        session.Feed(new Failure.Upgrade(null));
        session.Feed(new Failure.Upgrade(null));
        session.Feed(new Input.Opened(), advanceSeconds: 5);

        session.Feed(new Failure.SocketClosed(1001, null), advanceSeconds: 29, random: 0.99);

        Assert.True(session.Of<Output.Connect>().Single().Delay > TimeSpan.FromSeconds(1));
    }
}
