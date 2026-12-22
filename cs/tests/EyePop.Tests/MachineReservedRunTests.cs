using EyePop.Core;
using Xunit;

namespace EyePop.Tests;

public class MachineReservedRunTests
{
    [Fact]
    public void A_reserved_run_id_is_issued_to_its_source_and_never_to_a_command()
    {
        var session = new Session(State.WithReservedRun(new Settings()));

        session.Feed(new Input.SetPop(new Protocol.Pop([])));
        var setPop = session.Issued();
        session.Feed(new Input.SetSource(Session.Url(), State.ReservedRunId));
        var run = session.Issued();
        session.Feed(new Input.Ping());

        Assert.Equal((State.ReservedRunId, "2", "3"), (run, setPop, session.Issued()));
    }
}
