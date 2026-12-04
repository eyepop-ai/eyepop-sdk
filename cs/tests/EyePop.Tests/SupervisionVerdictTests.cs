using EyePop.Core;
using EyePop.Protocol;
using Xunit;
using static EyePop.Tests.SupervisedSessions;

namespace EyePop.Tests;

/// <summary>What the core does with each kind of failure: retry, retry with a new token, or end the Runs. The verdict of each failure is the fixture classify.json; these tests prove the Machine acts on each kind of verdict.</summary>
public class SupervisionVerdictTests
{
    [Fact]
    public void A_retry_verdict_closes_no_run_and_a_forced_exchange_reaches_the_connect()
    {
        var session = WithLiveRun(out _);

        session.Fail(new Failure.SocketClosed(1008, "credential_expired"), random: 1.0);

        AssertRetries(session, TimeSpan.Zero, forceExchange: true);
    }

    [Fact]
    public void A_terminal_verdict_ends_the_run_with_the_cause_and_goes_idle()
    {
        var session = WithLiveRun(out var id);

        session.Fail(new Failure.Exchange(401));

        AssertTerminal(session, id, ErrorKind.ExchangeFailed);
        Assert.Equal(401, session.Of<Output.CloseRun>().Single().Cause().Status);
    }

    [Fact]
    public void An_unexpected_failure_tells_the_run_it_is_reconnecting_because_the_connection_failed()
    {
        var session = WithLiveRun(out _);

        session.Fail(new Failure.Unexpected(), random: 1.0);

        AssertRetries(session, TimeSpan.FromSeconds(1));
        var reconnecting = Assert.IsType<Reconnecting>(Assert.Single(session.Of<Output.Deliver>()).Message);
        Assert.Equal(ErrorKind.ConnectionFailed, reconnecting.Cause.Kind);
    }

    [Fact]
    public void An_upgrade_that_answers_503_waits_at_least_the_retry_after()
    {
        var session = WithLiveRun(out _);

        session.Fail(new Failure.Upgrade(503, TimeSpan.FromSeconds(30)), random: 0.0);

        AssertRetries(session, TimeSpan.FromSeconds(30));
    }

    /// <summary>A 503 that asks for a wait, named for the theory's report.</summary>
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
    [MemberData(nameof(RefusalsThatAskForAWait))]
    public void A_retry_after_of_hours_is_capped_at_the_backoff_cap_by_the_machine(Refusal503 refusal)
    {
        var session = WithLiveRun(out _);

        session.Fail(refusal.After(TimeSpan.FromHours(6)), random: 0.0);

        AssertRetries(session, TimeSpan.FromSeconds(60));
    }

    [Fact]
    public void An_upgrade_401_exchanges_again_and_retries_at_once()
    {
        var session = WithLiveRun(out _);

        session.Fail(new Failure.Upgrade(401));

        AssertRetries(session, TimeSpan.Zero, forceExchange: true);
    }

    [Fact]
    public void A_second_upgrade_refusal_after_the_retry_is_terminal()
    {
        var session = WithLiveRun(out var id);
        session.Fail(new Failure.Upgrade(401));

        session.Fail(new Failure.Upgrade(403));

        AssertTerminal(session, id, ErrorKind.UpgradeRefused);
    }

    [Fact]
    public void An_upgrade_401_after_another_failure_of_the_series_exchanges_again_with_backoff()
    {
        var session = WithLiveRun(out _);
        session.Fail(new Failure.Upgrade(503), random: 1.0);

        session.Fail(new Failure.Upgrade(401), random: 1.0);

        AssertRetries(session, TimeSpan.FromSeconds(2), forceExchange: true);
    }

    [Fact]
    public void A_second_401_after_a_backed_off_retry_is_terminal()
    {
        var session = WithLiveRun(out var id);
        session.Fail(new Failure.Upgrade(503), random: 1.0);
        session.Fail(new Failure.Upgrade(401), random: 1.0);

        session.Fail(new Failure.Upgrade(401));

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
    public void Close_1000_idle_leaves_the_pipeline_idle_when_nothing_is_open()
    {
        var session = Session.Opened();

        session.Fail(new Failure.SocketClosed(1000, "idle"));

        Assert.Single(session.Of<Output.GoIdle>());
        Assert.Null(session.ConnectDelay);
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
