using EyePop.Core;
using EyePop.Protocol;
using Xunit;
using static EyePop.Tests.SupervisedSessions;

namespace EyePop.Tests;

/// <summary>What a reconnect tells the Runs and what it sends on the new socket.</summary>
public class SupervisionReplayTests
{
    [Fact]
    public void Every_run_in_flight_sees_reconnecting_before_the_attempt_and_reconnected_after_it()
    {
        var session = Session.Opened();
        var a = session.SetSource(Session.Url(live: true));
        var b = session.SetSource(Session.Url());

        session.Fail(new Failure.SocketClosed(1001, null), random: 1.0);
        var reconnecting = session.Of<Output.Deliver>().ToList();
        Assert.Equal(new[] { a, b }, reconnecting.Select(d => d.RunId));
        var message = Assert.IsType<Reconnecting>(reconnecting[0].Message);
        Assert.Equal(1, message.Attempt);
        Assert.Equal(TimeSpan.FromSeconds(1), message.Delay);
        Assert.Equal(1001, message.Cause.CloseCode);

        session.Open();
        var after = session.Of<Output.Deliver>().ToList();
        Assert.Equal(new[] { a, b }, after.Select(d => d.RunId));
        Assert.All(after, d => Assert.IsType<Reconnected>(d.Message));
    }

    [Fact]
    public void A_reconnect_sets_the_current_pop_then_sends_every_unended_source_in_order_with_its_id()
    {
        var session = Session.Opened();
        var a = session.SetSource(Session.Url());
        var ended = session.SetSource(Session.Url());
        var c = session.SetSource(Session.Url(live: true));
        session.Heard(new End(ended, EndReason.Eos));
        session.Fail(new Failure.SocketClosed(1001, null));

        session.Open();

        var sent = session.Sent().ToList();
        Assert.Equal(new[] { "setPop", "setSource", "setSource" }, sent.Select(m => m["type"]!.GetValue<string>()));
        Assert.Equal(new[] { a, c }, sent.Skip(1).Select(m => m["id"]!.GetValue<string>()));
    }

    [Fact]
    public void A_setPop_still_pending_when_the_socket_drops_is_sent_again_after_the_current_pop()
    {
        var session = Session.Opened();
        session.Feed(new Input.SetPop(new Pop(new PopComponent[] { new RawComponent("source") })));
        var pending = session.Issued();
        session.Fail(new Failure.SocketClosed(1001, null));

        session.Open();

        var ids = session.Sent().Select(m => m["id"]!.GetValue<string>()).ToList();
        Assert.Equal(2, ids.Count);
        Assert.Equal(pending, ids[1]);
    }

    [Fact]
    public void Close_1011_with_a_setPop_pending_for_any_reason_but_pipeline_stopped_reconnects_and_sends_the_setPop_again()
    {
        var session = WithLiveRun(out _);
        session.Feed(new Input.SetPop(new Pop(new PopComponent[] { new RawComponent("source") })));
        var pending = session.Issued();

        session.Fail(new Failure.SocketClosed(1011, "internal"));

        Assert.Empty(session.Of<Output.CommandFailed>());
        AssertRetries(session);
        session.Open();
        Assert.Contains(session.Sent(), m => m["id"]!.GetValue<string>() == pending);
    }
}
