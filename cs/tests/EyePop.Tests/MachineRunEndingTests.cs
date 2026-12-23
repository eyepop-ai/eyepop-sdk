using EyePop.Core;
using EyePop.Protocol;
using Xunit;

namespace EyePop.Tests;

public class MachineRunEndingTests
{
    private static readonly IOException Broken = new("disk gone");

    private static (Session, string, Output.ReadUpload) Reading()
    {
        var session = Session.Opened();
        var id = session.SetSource(Session.UploadOf(UploadContent.FromStream(() => new MemoryStream())));
        session.Heard(new Send(id, 100));
        return (session, id, Assert.Single(session.Of<Output.ReadUpload>()));
    }

    private static void AssertStopped(Session session, string id, Exception? error)
    {
        Assert.Equal(EndMessageReason.Stopped, session.EndReason());
        var closed = Assert.Single(session.Of<Output.CloseRun>());
        Assert.Equal(id, closed.RunId);
        Assert.Same(error, closed.Error);
    }

    [Theory]
    [InlineData("an error answer")]
    [InlineData("a reconnect that does not send the source again")]
    [InlineData("close")]
    [InlineData("the give-up limit")]
    public void A_stream_failure_ends_the_Run_with_that_failure_however_the_source_ends(string ending)
    {
        var (session, id, read) = Reading();
        if (ending == "the give-up limit") session.SetSource(Session.Url(live: true));
        session.Feed(Session.UploadFailed(read, Broken));

        switch (ending)
        {
            case "an error answer":
                session.Heard(new ErrorMessage("no_such_source", "gone", id));
                break;
            case "a reconnect that does not send the source again":
                session.Fail(new Failure.SocketClosed(1001, null));
                session.Open();
                break;
            case "close":
                session.Feed(new Input.Quit());
                break;
            case "the give-up limit":
                session.Fail(new Failure.SocketClosed(1001, null));
                session.Fail(new Failure.Upgrade(null), advanceSeconds: 15 * 60);
                break;
        }

        // Close delivers no end message, so only the error of the Run can be checked there.
        if (ending == "close") Assert.Same(Broken, Assert.Single(session.Of<Output.CloseRun>()).Error);
        else AssertStopped(session, id, Broken);
    }

    [Fact]
    public void A_stream_failure_from_an_earlier_socket_is_dropped()
    {
        var (session, id, read) = Reading();
        session.Fail(new Failure.SocketClosed(1001, null));
        session.Open();
        session.Out.Clear();

        session.Feed(Session.UploadFailed(read, Broken));

        Assert.Empty(session.Out);
        Assert.False(session.State.Sources.Single(s => s.Id == id).Stopping);
    }

    [Fact]
    public void A_stream_failure_of_a_read_of_an_earlier_send_of_the_source_is_dropped()
    {
        var (session, id, stale) = Reading();
        session.Heard(new ErrorMessage("overloaded", "busy", id));
        session.Elapsed(new TimerKind.Resend(id));
        session.Heard(new Send(id, 100));
        var fresh = Assert.Single(session.Of<Output.ReadUpload>());
        Assert.NotEqual(stale.Token, fresh.Token);

        session.Feed(Session.UploadFailed(stale, Broken));
        Assert.Empty(session.Out);

        session.Feed(Session.UploadFailed(fresh, Broken));
        Assert.Equal("stopSource", Assert.Single(session.Sent())["type"]!.GetValue<string>());
    }

    [Fact]
    public void A_stream_failure_is_never_the_last_error_even_when_it_is_an_EyePopException()
    {
        var (session, id, read) = Reading();
        var callers = new EyePopException(ErrorKind.ConnectionFailed, "the caller's own pipeline failed");
        var before = session.State.Diagnostics.LastError;
        session.Feed(Session.UploadFailed(read, callers));

        session.Heard(new EndMessage(id, EndMessageReason.Stopped));

        Assert.Same(callers, Assert.Single(session.Of<Output.CloseRun>()).Error);
        Assert.Same(before, session.State.Diagnostics.LastError);
    }
}
