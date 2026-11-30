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
    private static Input.Bound[] BoundInputs(int epoch, string uploadId) =>
    [
        new Input.Received(epoch, new Result("1")),
        new Input.Failed(epoch, Failure.Silent),
        new Input.Opened(epoch),
        new Input.Reading(epoch),
        new Input.Exchanged(epoch, new DateTimeOffset(2030, 1, 1, 0, 0, 0, TimeSpan.Zero)),
        new Input.Malformed(epoch, "not json"),
        new Input.UploadRead(epoch, uploadId, 1, null, new byte[10], false),
    ];

    [Fact]
    public void A_bound_input_from_another_epoch_changes_nothing_and_asks_for_nothing()
    {
        var session = Session.Opened();
        var uploadId = session.SetSource(Session.UploadOf(Session.Bytes(9 * 1024 * 1024)));
        var before = session.State;

        foreach (var epoch in new[] { before.Epoch - 1, before.Epoch + 1 })
        {
            foreach (var input in BoundInputs(epoch, uploadId))
            {
                session.Feed(input);

                Assert.Empty(session.Out);
                Assert.Same(before, session.State);
            }
        }
    }

    [Fact]
    public void A_bound_input_from_another_epoch_is_dropped_in_every_phase()
    {
        var idle = new Session();
        var closed = Session.Opened().Feed(new Input.Quit());
        var connecting = new Session().Feed(new Input.Ping());
        var backingOff = Session.Opened().Fail(new Failure.SocketClosed(1001, null));

        foreach (var session in new[] { idle, closed, connecting, backingOff })
        {
            var before = session.State;
            foreach (var input in BoundInputs(before.Epoch - 1, "1"))
            {
                session.Feed(input);

                Assert.Empty(session.Out);
                Assert.Same(before, session.State);
            }
        }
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

        session.Elapsed(new TimerKind.Backoff(false));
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
