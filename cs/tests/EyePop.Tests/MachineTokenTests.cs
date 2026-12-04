using EyePop.Core;
using EyePop.Protocol;
using Xunit;

namespace EyePop.Tests;

/// <summary>The step decides when the key is exchanged again. It knows when the token expires, never the token.</summary>
public class MachineTokenTests
{
    // A live source whose socket opened with a token that has secondsLeft left, then dropped, with no backoff.
    private static Session DroppedWithTokenLeft(double secondsLeft, Settings? settings = null)
    {
        var session = new Session(State.Initial(settings ?? new Settings()));
        session.Feed(new Input.SetSource(Session.Url(live: true)));
        session.Exchanged(TimeSpan.FromSeconds(secondsLeft));
        session.Open();
        session.Fail(new Failure.SocketClosed(1001, null), random: 0.0);
        return session;
    }

    [Theory]
    [InlineData(61, false)]
    [InlineData(60, false)]
    [InlineData(59, true)]
    [InlineData(1, true)]
    [InlineData(-5, true)]
    public void A_token_with_less_than_60_seconds_left_is_exchanged_again_before_a_connect(double secondsLeft, bool exchange)
    {
        var session = DroppedWithTokenLeft(secondsLeft);

        Assert.Equal(exchange, Assert.Single(session.Of<Output.Connect>()).Exchange);
    }

    [Theory]
    [InlineData(11, false)]
    [InlineData(9, true)]
    public void The_margin_is_a_setting(double secondsLeft, bool exchange)
    {
        var settings = new Settings { TokenMargin = TimeSpan.FromSeconds(10) };

        var session = DroppedWithTokenLeft(secondsLeft, settings);

        Assert.Equal(exchange, Assert.Single(session.Of<Output.Connect>()).Exchange);
    }

    [Fact]
    public void The_first_connect_exchanges_because_there_is_no_token()
    {
        var session = new Session().Feed(new Input.Ping());

        Assert.True(Assert.Single(session.Of<Output.Connect>()).Exchange);
    }

    [Fact]
    public void A_token_that_ran_down_while_the_Pipeline_backed_off_is_exchanged_again()
    {
        var session = new Session();
        session.Feed(new Input.SetSource(Session.Url(live: true)));
        session.Exchanged(TimeSpan.FromSeconds(100));
        session.Open();
        session.Fail(new Failure.SocketClosed(1001, null), random: 1.0);
        Assert.Equal(TimeSpan.FromSeconds(1), session.ConnectDelay);

        // The margin is judged when the wait ends, not when it began: 100 s at the start, 59 s left then.
        session.Elapsed(new TimerKind.Backoff(), advanceSeconds: 41);

        Assert.True(Assert.Single(session.Of<Output.Connect>()).Exchange);
    }

    [Fact]
    public void A_forced_exchange_ignores_how_much_time_the_token_has_left()
    {
        var session = new Session();
        session.Feed(new Input.SetSource(Session.Url(live: true)));
        session.Exchanged(TimeSpan.FromHours(1));
        session.Open();

        session.Fail(new Failure.SocketClosed(1008, "credential_expired"));

        Assert.True(Assert.Single(session.Of<Output.Connect>()).Exchange);
    }

    [Fact]
    public void The_expiry_of_a_token_is_kept_in_the_state_while_connecting()
    {
        var session = new Session().Feed(new Input.Ping());
        var expires = session.Now + TimeSpan.FromMinutes(5);

        session.Feed(new Input.Exchanged(session.State.Epoch, expires));

        Assert.Equal(expires, session.State.Credential.ExpiresAt);
        Assert.Empty(session.Out);
    }

    [Fact]
    public void A_token_that_arrives_after_Quit_is_ignored()
    {
        var closed = new Session().Feed(new Input.Ping()).Feed(new Input.Quit());
        var before = closed.State;

        closed.Exchanged(TimeSpan.FromMinutes(5));

        Assert.Same(before, closed.State);
    }

    [Fact]
    public void A_forced_exchange_stays_owed_when_the_exchange_itself_is_retried()
    {
        var session = Session.Opened();
        session.SetSource(Session.Url(live: true));
        session.Fail(new Failure.Upgrade(401));

        session.Fail(new Failure.Exchange(503), random: 1.0);
        session.Elapsed(new TimerKind.Backoff());

        Assert.True(Assert.Single(session.Of<Output.Connect>()).Exchange);
    }

    [Fact]
    public void A_forced_exchange_is_paid_once_a_token_arrives()
    {
        var session = Session.Opened();
        session.SetSource(Session.Url(live: true));
        session.Fail(new Failure.Upgrade(401));

        session.Exchanged(TimeSpan.FromHours(1)).Open();
        session.Fail(new Failure.SocketClosed(1001, null), random: 0.0);

        Assert.False(Assert.Single(session.Of<Output.Connect>()).Exchange);
    }
}
