using EyePop.Core;
using EyePop.Protocol;
using Xunit;
using static EyePop.Tests.SupervisedSessions;

namespace EyePop.Tests;

public class SupervisionReplayTests
{
    // 1011 ends a pending setPop only when its reason is pipeline_stopped.
    [Theory]
    [InlineData(1001, null)]
    [InlineData(1011, "internal")]
    public void A_setPop_still_pending_when_the_socket_drops_is_sent_again_after_the_current_pop(int code, string? reason)
    {
        var session = WithLiveRun(out _);
        session.Feed(new Input.SetPop(new Protocol.Pop([new Protocol.RawComponent("source")])));
        var pending = session.Issued();

        session.Fail(new Failure.SocketClosed(code, reason));

        Assert.Empty(session.Of<Output.CommandFailed>());
        AssertRetries(session);
        session.Open();
        var pops = session.Sent().Where(m => m["type"]!.GetValue<string>() == "setPop").Select(m => m["id"]!.GetValue<string>()).ToList();
        Assert.Equal(2, pops.Count);
        Assert.Equal(pending, pops[1]);
    }
}
