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
    public void A_close_that_leaves_the_Pipeline_idle_or_ends_the_Jobs_says_the_socket_failed(int code, string reason)
    {
        var session = Session.Opened();

        session.Fail(new Failure.SocketClosed(code, reason));

        Assert.True(Assert.Single(session.Of<Output.GoIdle>()).SocketFailed);
    }

    [Fact]
    public void Quit_lets_go_of_a_socket_that_may_still_flush_it()
    {
        var session = Session.Opened();

        session.Feed(new Input.Quit());

        Assert.False(Assert.Single(session.Of<Output.GoIdle>()).SocketFailed);
    }

    [Fact]
    public void A_pop_the_server_refuses_after_a_reconnect_leaves_a_healthy_socket()
    {
        var session = Session.Opened();
        session.Fail(new Failure.SocketClosed(1001, null));
        session.Open();
        var replay = session.Sent().Single()["id"]!.GetValue<string>();

        session.Heard(new ErrorMessage("pop_invalid", "no", replay));

        Assert.False(Assert.Single(session.Of<Output.GoIdle>()).SocketFailed);
    }
}
