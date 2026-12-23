using EyePop.Core;
using EyePop.Protocol;
using Xunit;
using static EyePop.Tests.SupervisedSessions;

namespace EyePop.Tests;

public class SupervisionVerdictTests
{
    [Theory]
    [InlineData("credential_expired", 0)]
    [InlineData("upgrade 401", 0)]
    [InlineData("upgrade 401 after another failure", 2)]
    public void A_refused_token_retries_every_run_with_a_new_one(string refusal, int delaySeconds)
    {
        var session = WithLiveRun(out _);
        if (refusal == "upgrade 401 after another failure") session.Fail(new Failure.Upgrade(503), random: 1.0);

        session.Fail(refusal == "credential_expired" ? new Failure.SocketClosed(1008, "credential_expired") : new Failure.Upgrade(401), random: 1.0);

        AssertRetries(session, TimeSpan.FromSeconds(delaySeconds), forceExchange: true);
    }

    public sealed class Refusal503
    {
        private readonly string _name;
        private readonly Func<TimeSpan, Failure> _failure;

        internal Refusal503(string name, Func<TimeSpan, Failure> failure) => (_name, _failure) = (name, failure);

        internal Failure After(TimeSpan retryAfter) => _failure(retryAfter);

        public override string ToString() => _name;
    }

    public static TheoryData<Refusal503> RefusalsThatAskForAWait => new()
    {
        new Refusal503("upgrade", after => new Failure.Upgrade(503, after)),
        new Refusal503("exchange", after => new Failure.Exchange(503, after)),
    };

    [Theory]
    [InlineData(false, 403)]
    [InlineData(true, 401)]
    public void A_second_upgrade_refusal_after_the_retry_is_terminal(bool backedOff, int second)
    {
        var session = WithLiveRun(out var id);
        if (backedOff) session.Fail(new Failure.Upgrade(503), random: 1.0);
        session.Fail(new Failure.Upgrade(401), random: 1.0);

        session.Fail(new Failure.Upgrade(second));

        AssertTerminal(session, id, ErrorKind.UpgradeRefused);
    }

    [Fact]
    public void A_successful_open_gives_the_next_upgrade_refusal_its_retry_back()
    {
        var session = WithLiveRun(out _);
        session.Fail(new Failure.Upgrade(401));
        session.Open();

        session.Fail(new Failure.SocketClosed(1001, null));
        session.Fail(new Failure.Upgrade(401));

        AssertRetries(session, forceExchange: true);
    }

    [Fact]
    public void Close_1000_idle_reconnects_when_a_source_is_open()
    {
        var session = WithLiveRun(out _);

        session.Fail(new Failure.SocketClosed(1000, "idle"));

        Assert.NotNull(session.ConnectDelay);
    }

    [Fact]
    public void A_terminal_failure_fails_the_pending_commands_too()
    {
        var session = WithLiveRun(out _);
        session.Feed(new Input.Ping());
        var ping = session.Issued();

        session.Fail(new Failure.Exchange(401));

        Assert.Equal(ping, Assert.Single(session.Of<Output.CommandFailed>()).CommandId);
    }
}
