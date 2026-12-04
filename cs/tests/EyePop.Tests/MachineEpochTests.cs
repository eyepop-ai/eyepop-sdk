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
    private static Input.Bound[] OpenInputs(int epoch, string runId, string uploadId) =>
    [
        new Input.Received(epoch, new Dropped(runId, 1)),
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
        var run = session.SetSource(Session.Url());
        var upload = session.SetSource(Session.UploadOf(Session.Bytes(9 * 1024 * 1024)));
        var epoch = session.State.Epoch;

        // The same inputs with the right epoch are not no-ops, so the epoch is what drops them.
        Assert.NotSame(session.State, new Session(session.State).Feed(new Input.Reading(epoch)).State);
        Assert.NotEmpty(new Session(session.State).Feed(new Input.Received(epoch, new Dropped(run, 1))).Out);

        AssertDropped(session, OpenInputs(epoch - 1, run, upload));
        AssertDropped(session, OpenInputs(epoch + 1, run, upload));
    }

    [Fact]
    public void A_connecting_Pipeline_drops_what_another_epoch_reports()
    {
        var session = new Session().Feed(new Input.Ping());
        var epoch = session.State.Epoch;

        AssertDropped(session, ConnectingInputs(epoch - 1));
        AssertDropped(session, ConnectingInputs(epoch + 1));
    }
}
