using EyePop.Core;
using Xunit;

namespace EyePop.Tests;

/// <summary>Sessions with a live Run, and the checks that a failure led to a retry or to the end of the Run.</summary>
internal static class SupervisedSessions
{
    public static Session WithLiveRun(out string id)
    {
        var session = Session.Opened();
        id = session.SetSource(Session.Url(live: true));
        return session;
    }

    public static void AssertRetries(Session session, TimeSpan? delay = null, bool forceExchange = false)
    {
        Assert.NotNull(session.ConnectDelay);
        if (delay is { } d) Assert.Equal(d, session.ConnectDelay);
        // The token of these sessions is fresh, so only a forced exchange is owed. A connect at once says so; a wait keeps it in the state.
        var forced = session.Of<Output.Connect>().Select(c => c.Exchange).Concat(session.Of<Output.Connect>().Any() ? [] : [session.State.Credential.ExchangeOwed]).Single();
        Assert.Equal(forceExchange, forced);
        Assert.Empty(session.Of<Output.CloseRun>());
        Assert.DoesNotContain(session.Out, o => o is Output.GoIdle);
    }

    public static void AssertTerminal(Session session, string id, ErrorKind kind)
    {
        var closed = Assert.Single(session.Of<Output.CloseRun>());
        Assert.Equal(id, closed.RunId);
        Assert.Equal(kind, closed.Cause().Kind);
        Assert.Single(session.Of<Output.GoIdle>());
        Assert.Null(session.ConnectDelay);
        Assert.Empty(session.State.Sources);
    }
}
