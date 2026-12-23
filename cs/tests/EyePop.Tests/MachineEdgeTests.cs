using System.Text.Json.Nodes;
using EyePop.Core;
using EyePop.Protocol;
using Xunit;

namespace EyePop.Tests;

public class MachineEdgeTests
{
    private static readonly Protocol.Pop AnotherPop = new([new Protocol.RawComponent("source")]);

    private static Session FirstPopRefused()
    {
        var session = new Session().Feed(new Input.SetPop(AnotherPop));
        var refusedId = session.Issued();
        session.Open();
        session.Heard(new ErrorMessage("pop_invalid", "no such ability", refusedId));
        return session;
    }

    [Fact]
    public void A_new_setPop_after_the_first_pop_was_refused_goes_out_and_unblocks_the_commands_after_it()
    {
        var session = FirstPopRefused();

        session.Feed(new Input.SetPop(AnotherPop));

        var retry = Assert.Single(session.Sent());
        Assert.Equal("setPop", retry["type"]!.GetValue<string>());
        Assert.Empty(session.Of<Output.CommandFailed>());

        session.Feed(new Input.Ping());

        Assert.Equal("ping", Assert.Single(session.Sent())["type"]!.GetValue<string>());
    }

    [Fact]
    public void A_refused_setPop_after_a_pop_applied_does_not_block_other_commands()
    {
        var session = Session.Opened();
        session.Feed(new Input.SetPop(AnotherPop));
        session.Heard(new ErrorMessage("pop_invalid", "no", session.Issued()));

        session.Feed(new Input.Ping());

        Assert.Equal("ping", Assert.Single(session.Sent())["type"]!.GetValue<string>());
    }

    [Fact]
    public void A_source_opened_after_the_first_pop_was_refused_is_closed_with_that_error()
    {
        var session = FirstPopRefused();

        var id = session.SetSource(Session.UrlSource());

        var closed = Assert.Single(session.Of<Output.CloseRun>());
        Assert.Equal(id, closed.RunId);
        Assert.Equal("pop_invalid", closed.Cause().ErrorCode);
        Assert.Empty(session.State.Sources);
    }

    [Fact]
    public void The_server_stopping_the_pipeline_while_a_setPop_is_pending_fails_only_the_setPop_and_reconnects_unblocked()
    {
        var session = Session.Opened();
        session.Feed(new Input.Ping());
        var ping = session.Issued();
        session.Feed(new Input.SetPop(AnotherPop));
        var setPop = session.Issued();

        session.Fail(new Failure.SocketClosed(1011, "pipeline_stopped"));

        var failed = Assert.Single(session.Of<Output.CommandFailed>());
        Assert.Equal(setPop, failed.CommandId);
        Assert.Contains(session.State.Pending, p => p.Id == ping);
        Assert.Contains(session.Out, o => o is Output.CloseSocket);
        Assert.NotNull(session.ConnectDelay);
        Assert.Null(session.State.PopError);
    }

    [Fact]
    public void Quit_fails_the_commands_still_pending_except_the_setPop_a_reconnect_sent()
    {
        var session = Session.Opened();
        session.Fail(new Failure.SocketClosed(1001, null));
        session.Open();
        Assert.Single(session.State.Pending, p => p.SentByReconnect);
        session.Feed(new Input.Ping());
        var ping = session.Issued();

        session.Feed(new Input.Quit());

        var failed = Assert.Single(session.Of<Output.CommandFailed>());
        Assert.Equal(ping, failed.CommandId);
    }

    [Fact]
    public void Stopping_an_id_that_is_not_open_leaves_the_open_source_alone()
    {
        var session = Session.Opened();
        session.SetSource(Session.UrlSource(live: true));
        var before = session.State;

        session.Feed(new Input.StopSource("no-such-id"));

        Assert.Empty(session.Out);
        Assert.Same(before, session.State);
    }

    public sealed class MessageAbout
    {
        private readonly string _name;
        private readonly IMessage _message;

        internal MessageAbout(string name, IMessage message) => (_name, _message) = (name, message);

        internal IMessage Message => _message;

        public override string ToString() => _name;
    }

    public static TheoryData<MessageAbout> MessagesThatConcernNothing => new()
    {
        new MessageAbout("result for another id", new Result("no-such-id")),
        new MessageAbout("pong for another id", new Pong("no-such-id")),
        new MessageAbout("credit for another id", new Credit("no-such-id", 1000)),
        new MessageAbout("send for another id", new Send("no-such-id", 1000)),
        new MessageAbout("dropped for another id", new DroppedMessage("no-such-id", 1)),
        new MessageAbout("done", new Done()),
        new MessageAbout("unknown", new UnknownMessage(new JsonObject { ["type"] = "from-the-future" })),
    };

    [Theory]
    [MemberData(nameof(MessagesThatConcernNothing))]
    public void A_message_that_concerns_nothing_changes_nothing(MessageAbout about)
    {
        var session = Session.Opened();
        session.Feed(new Input.Ping());
        session.SetSource(Session.UploadOf(Session.Bytes(9 * 1024 * 1024)));
        var before = session.State;

        session.Heard(about.Message);

        Assert.Empty(session.Out);
        Assert.Same(before, session.State);
    }

    [Fact]
    public void A_read_answer_from_an_earlier_socket_is_ignored_even_while_a_new_one_is_open()
    {
        var session = Session.Opened();
        session.SetSource(Session.UploadOf(Session.Bytes(9 * 1024 * 1024)));
        var id = session.State.Sources.Single().Id;
        session.Heard(new Send(id, 1000));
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
        session.Heard(new Send(id, total + 5000));
        var read = Assert.Single(session.Of<Output.ReadUpload>());
        Assert.Equal(64 * 1024, read.Count);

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

    [Theory]
    [InlineData(30, true)]
    [InlineData(29, false)]
    public void A_socket_open_for_the_healthy_window_starts_the_backoff_again(double secondsOpen, bool backoffStartsAgain)
    {
        var session = new Session(State.Initial(new Settings { InitialDelay = TimeSpan.FromSeconds(1), HealthyDuration = TimeSpan.FromSeconds(30) }));
        session.Feed(new Input.Ping());
        session.Fail(new Failure.Upgrade(null));
        session.Fail(new Failure.Upgrade(null));
        session.Open(advanceSeconds: 5);

        session.Fail(new Failure.SocketClosed(1001, null), advanceSeconds: secondsOpen, random: 0.99);

        Assert.Equal(backoffStartsAgain, session.ConnectDelay <= TimeSpan.FromSeconds(1));
    }

    [Fact]
    public void A_refused_ping_while_no_pop_is_held_does_not_block_the_commands_after_it()
    {
        var session = new Session().Feed(new Input.Ping());
        var pingId = session.Issued();
        session.Open();
        session.Heard(new ErrorMessage("unsupported", "no", pingId));

        session.Feed(new Input.Ping());

        Assert.Equal("ping", Assert.Single(session.Sent())["type"]!.GetValue<string>());
        Assert.Empty(session.Of<Output.CommandFailed>());
    }

    [Fact]
    public void A_connect_from_idle_gives_an_upgrade_refusal_its_retry_back()
    {
        var session = new Session().Feed(new Input.Ping());
        session.Fail(new Failure.Upgrade(401));
        session.Fail(new Failure.Upgrade(401));
        Assert.Equal(Phase.Idle, session.State.Phase);

        session.Feed(new Input.Ping());
        session.Fail(new Failure.Upgrade(401));

        Assert.NotEqual(Phase.Idle, session.State.Phase);
        Assert.Single(session.Of<Output.Connect>());
    }

    [Fact]
    public void Cancelling_a_source_that_is_not_waiting_to_be_sent_again_does_not_start_the_healthy_clock()
    {
        var session = Session.Opened();
        var id = session.SetSource(Session.UrlSource(live: true));
        session.Fail(new Failure.SocketClosed(1001, null));
        var before = session.State.Series.HealthySince;

        session.Feed(new Input.StopSource(id), advanceSeconds: 5);

        Assert.Equal(before, session.State.Series.HealthySince);
    }
}
