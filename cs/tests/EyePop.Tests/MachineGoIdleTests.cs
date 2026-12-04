using EyePop.Core;
using EyePop.Protocol;
using Xunit;

namespace EyePop.Tests;

/// <summary>GoIdle tells the shell whether the socket it lets go of already failed, so a dead one is closed at once, not drained.</summary>
public class MachineGoIdleTests
{
    [Theory]
    [InlineData(1000, "idle")]
    [InlineData(1008, "unexpected_bytes")]
    [InlineData(1009, "message_too_big")]
    public void A_close_that_leaves_the_Pipeline_idle_or_ends_the_Runs_says_the_socket_failed(int code, string reason)
    {
        var session = Session.Opened();

        session.Fail(new Failure.SocketClosed(code, reason));

        Assert.True(Assert.Single(session.Of<Output.GoIdle>()).SocketFailed);
    }
}
