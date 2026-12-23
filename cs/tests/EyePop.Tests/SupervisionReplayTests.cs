using EyePop.Core;
using EyePop.Protocol;
using Xunit;
using static EyePop.Tests.SupervisedSessions;

namespace EyePop.Tests;

public class SupervisionReplayTests
{
    [Fact]
    public void A_setPop_still_pending_when_the_socket_drops_is_sent_again_after_the_current_pop()
    {
        var session = Session.Opened();
        session.Feed(new Input.SetPop(new Protocol.Pop([new Protocol.RawComponent("source")])));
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
        session.Feed(new Input.SetPop(new Protocol.Pop([new Protocol.RawComponent("source")])));
        var pending = session.Issued();

        session.Fail(new Failure.SocketClosed(1011, "internal"));

        Assert.Empty(session.Of<Output.CommandFailed>());
        AssertRetries(session);
        session.Open();
        Assert.Contains(session.Sent(), m => m["id"]!.GetValue<string>() == pending);
    }
}
