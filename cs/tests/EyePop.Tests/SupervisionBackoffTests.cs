using EyePop.Core;
using EyePop.Protocol;
using Xunit;
using static EyePop.Tests.SupervisedSessions;

namespace EyePop.Tests;

public class SupervisionBackoffTests
{
    [Fact]
    public void The_credential_expired_reconnect_at_once_is_once_per_series_and_comes_back_after_30_healthy_seconds()
    {
        var session = WithLiveRun(out _);

        session.Fail(new Failure.SocketClosed(1008, "credential_expired"), random: 1.0);
        Assert.Equal(TimeSpan.Zero, session.ConnectDelay);

        session.Open();
        session.Fail(new Failure.SocketClosed(1008, "credential_expired"), advanceSeconds: 2, random: 1.0);
        Assert.Equal(TimeSpan.FromSeconds(2), session.ConnectDelay);
        Assert.True(session.State.Credential.ExchangeOwed);

        session.Elapsed(new TimerKind.Backoff());
        Assert.True(Assert.Single(session.Of<Output.Connect>()).Exchange);

        session.Open();
        session.Fail(new Failure.SocketClosed(1008, "credential_expired"), advanceSeconds: 31, random: 1.0);
        Assert.Equal(TimeSpan.Zero, session.ConnectDelay);
    }
}
