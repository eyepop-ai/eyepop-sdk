using EyePop.Core;
using EyePop.Protocol;
using Xunit;

namespace EyePop.Tests;

/// <summary>
/// The epoch counts connects. The shell stamps every input about a socket or an attempt with the epoch of the
/// Connect that made it, and the step drops what carries another one.
/// </summary>
public class MachineEpochTests
{
    // Inputs the phase would accept, so only the epoch can be what drops them.
    private static Input.Bound[] OpenInputs(int epoch, string jobId, string uploadId) =>
    [
        new Input.Received(epoch, new Dropped(jobId, 1)),
        new Input.Failed(epoch, Failure.Silent),
        new Input.Malformed(epoch, "not json"),
        new Input.Reading(epoch),
        new Input.UploadRead(epoch, uploadId, 1, null, new byte[10], false),
        new Input.UploadFailed(epoch, uploadId, 1, new IOException("stream failed")),
    ];

    private static Input.Bound[] ConnectingInputs(int epoch) =>
    [
        new Input.Opened(epoch),
        new Input.Exchanged(epoch, new DateTimeOffset(2030, 1, 1, 0, 0, 0, TimeSpan.Zero)),
        new Input.Failed(epoch, new Failure.Upgrade(null)),
    ];

    private static void AssertDropped(Session session, IEnumerable<Input.Bound> inputs)
    {
        var before = session.State;
        foreach (var input in inputs)
        {
            session.Feed(input);

            Assert.Empty(session.Out);
            Assert.Same(before, session.State);
        }
    }

    [Fact]
    public void An_open_socket_drops_what_another_epoch_reports()
    {
        var session = Session.Opened();
        var job = session.SetSource(Session.Url());
        var upload = session.SetSource(Session.UploadOf(Session.Bytes(9 * 1024 * 1024)));
        var epoch = session.State.Epoch;

        // The same inputs with the right epoch are not no-ops, so the epoch is what drops them.
        Assert.NotSame(session.State, new Session(session.State).Feed(new Input.Reading(epoch)).State);
        Assert.NotEmpty(new Session(session.State).Feed(new Input.Received(epoch, new Dropped(job, 1))).Out);

        AssertDropped(session, OpenInputs(epoch - 1, job, upload));
        AssertDropped(session, OpenInputs(epoch + 1, job, upload));
    }

    [Fact]
    public void A_connecting_Pipeline_drops_what_another_epoch_reports()
    {
        var session = new Session().Feed(new Input.Ping());
        var epoch = session.State.Epoch;

        AssertDropped(session, ConnectingInputs(epoch - 1));
        AssertDropped(session, ConnectingInputs(epoch + 1));
    }

    [Fact]
    public void A_stale_unexpected_failure_after_a_reconnect_leaves_the_new_socket_open()
    {
        var session = Session.Opened();
        var first = session.State.Epoch;
        session.Fail(new Failure.SocketClosed(1001, null));
        session.Open();

        // A bug thrown by work that started on the first socket reaches the step late.
        session.Feed(new Input.Failed(first, new Failure.Unexpected()));

        Assert.Equal(Phase.Open, session.State.Phase);
        Assert.Empty(session.Out);
    }

    [Fact]
    public void A_connect_raises_the_epoch_and_an_open_keeps_it()
    {
        var session = new Session();
        Assert.Equal(0, session.State.Epoch);

        session.Feed(new Input.Ping());
        var connect = Assert.Single(session.Of<Output.Connect>());
        Assert.Equal(1, connect.Epoch);
        Assert.Equal(1, session.State.Epoch);

        session.Open();
        Assert.Equal(1, session.State.Epoch);

        // Waiting out a backoff is not a connect yet.
        session.Fail(new Failure.SocketClosed(1001, null));
        Assert.Equal(1, session.State.Epoch);

        session.Elapsed(new TimerKind.Backoff());
        Assert.Equal(2, Assert.Single(session.Of<Output.Connect>()).Epoch);
        Assert.Equal(2, session.State.Epoch);
    }

    [Fact]
    public void An_open_the_step_wants_is_accepted_before_anything_is_sent()
    {
        var session = new Session().Feed(new Input.Ping());

        session.Open();

        Assert.Equal(1, Assert.IsType<Output.Accept>(session.Out.First()).Epoch);
        Assert.NotEmpty(session.Sent());
    }

    [Fact]
    public void A_stale_or_a_duplicate_open_is_not_accepted()
    {
        var session = Session.Opened();
        var first = session.State.Epoch;
        session.Fail(new Failure.SocketClosed(1001, null));

        session.Feed(new Input.Opened(first));
        Assert.Empty(session.Out);
        Assert.Equal(Phase.BackingOff, session.State.Phase);

        session.Open();
        Assert.Single(session.Of<Output.Accept>());

        session.Open();
        Assert.Empty(session.Out);
    }

    [Fact]
    public void An_open_after_the_Pipeline_went_idle_or_closed_is_not_accepted()
    {
        var idle = new Session().Feed(new Input.Ping());
        idle.Fail(new Failure.Exchange(401));
        idle.Open();
        Assert.Empty(idle.Out);

        var closed = new Session().Feed(new Input.Ping()).Feed(new Input.Quit());
        closed.Open();
        Assert.Empty(closed.Out);
    }
}
