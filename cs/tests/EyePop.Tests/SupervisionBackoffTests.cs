using EyePop.Core;
using EyePop.Protocol;
using Xunit;
using static EyePop.Tests.SupervisedSessions;

namespace EyePop.Tests;

public class SupervisionBackoffTests
{
    [Fact]
    public void The_credential_expired_reconnect_at_once_is_for_the_first_failure_of_a_series_only()
    {
        var session = WithLiveRun(out _);

        session.Fail(new Failure.SocketClosed(1008, "credential_expired"), random: 1.0);
        Assert.Equal(TimeSpan.Zero, session.ConnectDelay);

        session.Open();
        session.Fail(new Failure.SocketClosed(1008, "credential_expired"), advanceSeconds: 2, random: 1.0);
        Assert.Equal(TimeSpan.FromSeconds(2), session.ConnectDelay);
        Assert.True(session.State.Credential.ExchangeOwed);
    }

    [Fact]
    public void The_credential_expired_reconnect_at_once_comes_back_after_30_healthy_seconds()
    {
        var session = WithLiveRun(out _);
        session.Fail(new Failure.SocketClosed(1008, "credential_expired"));
        session.Open();

        session.Fail(new Failure.SocketClosed(1008, "credential_expired"), advanceSeconds: 31, random: 1.0);

        Assert.Equal(TimeSpan.Zero, session.ConnectDelay);
    }
}
