using EyePop.Core;
using EyePop.Protocol;
using Xunit;
using static EyePop.Tests.SupervisedSessions;

namespace EyePop.Tests;

/// <summary>How long the core waits between connects: the backoff series, and the reconnect at once for an expired credential.</summary>
public class SupervisionBackoffTests
{
    [Fact]
    public void Backoff_doubles_with_each_failure_of_a_series()
    {
        var session = Session.Opened();

        session.Fail(new Failure.SocketClosed(1001, null), random: 1.0);
        Assert.Equal(TimeSpan.FromSeconds(1), session.ConnectDelay);
        session.Fail(new Failure.Upgrade(null), random: 1.0);
        Assert.Equal(TimeSpan.FromSeconds(2), session.ConnectDelay);
        session.Fail(new Failure.Upgrade(null), random: 1.0);
        Assert.Equal(TimeSpan.FromSeconds(4), session.ConnectDelay);
    }

    [Fact]
    public void A_socket_open_for_less_than_30_seconds_keeps_the_backoff_growing()
    {
        var session = Session.Opened();
        session.Fail(new Failure.SocketClosed(1001, null), random: 1.0);
        session.Open();

        session.Fail(new Failure.SocketClosed(1001, null), advanceSeconds: 5, random: 1.0);

        Assert.Equal(TimeSpan.FromSeconds(2), session.ConnectDelay);
    }

    [Fact]
    public void A_socket_open_for_30_seconds_resets_the_backoff()
    {
        var session = Session.Opened();
        session.Fail(new Failure.SocketClosed(1001, null), random: 1.0);
        session.Fail(new Failure.Upgrade(null), random: 1.0);
        session.Open();

        session.Fail(new Failure.SocketClosed(1001, null), advanceSeconds: 31, random: 1.0);

        Assert.Equal(TimeSpan.FromSeconds(1), session.ConnectDelay);
    }

    [Fact]
    public void The_credential_expired_reconnect_at_once_is_for_the_first_failure_of_a_series_only()
    {
        var session = WithLiveJob(out _);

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
        var session = WithLiveJob(out _);
        session.Fail(new Failure.SocketClosed(1008, "credential_expired"));
        session.Open();

        session.Fail(new Failure.SocketClosed(1008, "credential_expired"), advanceSeconds: 31, random: 1.0);

        Assert.Equal(TimeSpan.Zero, session.ConnectDelay);
    }
}
