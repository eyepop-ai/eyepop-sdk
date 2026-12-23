using EyePop.Core;
using EyePop.Protocol;
using Xunit;
using static EyePop.Tests.SupervisedSessions;

namespace EyePop.Tests;

public class SupervisionPopRefusalTests
{
    [Fact]
    public void A_first_setPop_that_fails_with_1011_keeps_other_commands_failing_until_a_pop_works()
    {
        var session = new Session();
        session.Feed(new Input.SetPop(new Protocol.Pop([new Protocol.RawComponent("source")])));
        session.Open();
        session.Fail(new Failure.SocketClosed(1011, "pipeline_stopped"));

        session.Feed(new Input.Ping());

        Assert.Equal(ErrorKind.Closed, Assert.Single(session.Of<Output.CommandFailed>()).Error.Kind);
    }
}
