using EyePop.Core;
using EyePop.Protocol;
using Xunit;
using static EyePop.Tests.SupervisedSessions;

namespace EyePop.Tests;

/// <summary>A setPop the server refuses or stops: which Jobs end and which commands fail until a pop works.</summary>
public class SupervisionPopRefusalTests
{
    [Fact]
    public void The_same_failure_for_the_setPop_a_reconnect_sends_ends_every_job_and_goes_idle()
    {
        var session = Session.Opened();
        var a = session.SetSource(Session.Url(live: true));
        var b = session.SetSource(Session.Url());
        session.Fail(new Failure.SocketClosed(1001, null));
        session.Open();
        var replay = session.Sent().First()["id"]!.GetValue<string>();

        session.Heard(new ErrorMessage("pop_invalid", "no such ability", replay));

        Assert.Equal(new[] { a, b }.Order(), session.Of<Output.CloseJob>().Select(c => c.JobId).Order());
        Assert.All(session.Of<Output.CloseJob>(), c => Assert.Equal(ErrorKind.CommandRejected, c.Cause().Kind));
        Assert.Single(session.Of<Output.GoIdle>());
        Assert.Null(session.State.Pop);
    }

    [Fact]
    public void A_setPop_with_a_pop_that_works_brings_an_idle_pipeline_back_and_other_commands_fail_until_then()
    {
        var session = WithLiveJob(out _);
        session.Fail(new Failure.SocketClosed(1001, null));
        session.Open();
        var replay = session.Sent().First()["id"]!.GetValue<string>();
        session.Heard(new ErrorMessage("pop_invalid", "no such ability", replay));

        var job = session.SetSource(Session.Url());
        Assert.Equal(ErrorKind.CommandRejected, Assert.Single(session.Of<Output.CloseJob>()).Cause().Kind);
        Assert.Null(session.ConnectDelay);
        Assert.Empty(session.State.Sources);

        session.Feed(new Input.SetPop(new Pop(new PopComponent[] { new RawComponent("source") })));
        Assert.NotNull(session.ConnectDelay);
        session.Open();
        var sent = Assert.Single(session.Sent());
        Assert.Equal("setPop", sent["type"]!.GetValue<string>());
        Assert.NotEqual(job, sent["id"]!.GetValue<string>());
    }

    [Fact]
    public void A_refused_first_setPop_keeps_other_commands_failing_until_a_pop_works()
    {
        var session = new Session();
        session.Feed(new Input.SetPop(new Pop(new PopComponent[] { new RawComponent("source") })));
        var pop = session.Issued();
        session.Open();

        session.Heard(new ErrorMessage("pop_invalid", "no such ability", pop));
        session.Feed(new Input.SetSource(Session.Url()));

        Assert.Equal(ErrorKind.CommandRejected, Assert.Single(session.Of<Output.CloseJob>()).Cause().Kind);
        Assert.Empty(session.Of<Output.Send>());
    }

    [Fact]
    public void A_first_setPop_that_fails_with_1011_keeps_other_commands_failing_until_a_pop_works()
    {
        var session = new Session();
        session.Feed(new Input.SetPop(new Pop(new PopComponent[] { new RawComponent("source") })));
        session.Open();
        session.Fail(new Failure.SocketClosed(1011, "pipeline_stopped"));

        session.Feed(new Input.Ping());

        Assert.Equal(ErrorKind.Closed, Assert.Single(session.Of<Output.CommandFailed>()).Error.Kind);
    }
}
