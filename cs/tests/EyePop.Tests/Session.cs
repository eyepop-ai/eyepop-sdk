using System.Text.Json.Nodes;
using EyePop.Core;
using EyePop.Protocol;
using Xunit;

namespace EyePop.Tests;

/// <summary>Reads a frame the core or the fake socket sent.</summary>
internal static class Frames
{
    public static string Type(JsonNode node) => node["type"]!.GetValue<string>();
}

internal static class OutputExtensions
{
    /// <summary>The Error a Job closed with, for the many tests whose Job ends with one.</summary>
    public static EyePopException Cause(this Output.CloseJob closed) => Assert.IsType<EyePopException>(closed.Error);
}

/// <summary>Drives the pure step with a replayable input sequence and a clock the test advances.</summary>
internal sealed class Session
{
    public State State { get; private set; }
    public DateTimeOffset Now { get; private set; } = FakeTime.Start;

    /// <summary>The monotonic reading the core is given. It moves with Now.</summary>
    private TimeSpan Monotonic { get; set; }

    public List<Output> Out { get; private set; } = new();

    public Session(State? state = null) => State = state ?? State.Initial(new Settings());

    /// <summary>A session whose socket is open, with a token that lasts an hour, and whose pop (an empty one) has applied. Job ids continue from "2".</summary>
    public static Session Opened()
    {
        var session = new Session()
            .Feed(new Input.SetPop(new Pop(Array.Empty<PopComponent>())))
            .Exchanged(TimeSpan.FromHours(1))
            .Open()
            .Heard(new Result("1"));
        session.Out.Clear();
        return session;
    }

    public Session Feed(Input input, double advanceSeconds = 0, double random = 0.5)
    {
        Now += TimeSpan.FromSeconds(advanceSeconds);
        Monotonic += TimeSpan.FromSeconds(advanceSeconds);
        var (state, outputs) = Machine.Step(State, input, new Moment(Now, random, Monotonic));
        State = state;
        Out = outputs.ToList();
        return this;
    }

    /// <summary>The shell exchanged the key for a token that lasts this long from now.</summary>
    public Session Exchanged(TimeSpan lifetime) =>
        Feed(new Input.Exchanged(State.Epoch, Now + lifetime));

    /// <summary>
    /// The socket of the latest connect opens. Like Heard and Fail, it stamps the state's epoch, as the shell stamps what its
    /// socket reports. A Pipeline that waits out a backoff has connected by then, so the wait ends first.
    /// </summary>
    public Session Open(double advanceSeconds = 0, double random = 0.5)
    {
        EndBackoff();
        return Feed(new Input.Opened(State.Epoch), advanceSeconds, random);
    }

    /// <summary>The server says something on the current socket.</summary>
    public Session Heard(IMessage message, double advanceSeconds = 0, double random = 0.5) =>
        Feed(new Input.Received(State.Epoch, message), advanceSeconds, random);

    /// <summary>The shell is about to wait for a frame from the current socket.</summary>
    public Session Reading(double advanceSeconds = 0) =>
        Feed(new Input.Reading(State.Epoch), advanceSeconds);

    /// <summary>The shell observed a failure of the current socket or connect attempt. An attempt that fails began after any backoff.</summary>
    public Session Fail(Failure failure, double advanceSeconds = 0, double random = 0.5)
    {
        EndBackoff();
        return Feed(new Input.Failed(State.Epoch, failure), advanceSeconds, random);
    }

    private void EndBackoff()
    {
        if (State.Phase == Phase.BackingOff)
        {
            Elapsed(State.Timers.Armed.Single(t => t.Kind is TimerKind.Backoff).Kind);
        }
    }

    /// <summary>The delay before the connect the last step asked for: zero for a Connect at once, the timer's for a backoff, null for neither.</summary>
    public TimeSpan? ConnectDelay =>
        Of<Output.Connect>().Any()
            ? TimeSpan.Zero
            : Of<Output.StartTimer>().Where(t => State.Timers.Armed.Any(x => x.Id == t.Id && x.Kind is TimerKind.Backoff)).Select(t => (TimeSpan?)t.Delay).SingleOrDefault();

    public Session Elapsed(TimerKind kind, double advanceSeconds = 0, double random = 0.5) =>
        Feed(new Input.Elapsed(State.Timers.Armed.Single(t => t.Kind == kind).Id), advanceSeconds, random);

    public IEnumerable<T> Of<T>() where T : Output => Out.OfType<T>();

    public IEnumerable<JsonNode> Sent() =>
        Of<Output.Send>().Select(s => s.Frame).OfType<TextFrame>().Select(f => JsonNode.Parse(f.Text)!);

    /// <summary>The shell's answer to a read request: it echoes the epoch and the token.</summary>
    public static Input.UploadRead Reply(Output.ReadUpload read, ReadOnlyMemory<byte> data, bool last) =>
        new(read.Epoch, read.Id, read.Token, read.Member, data, last);

    /// <summary>The shell's report that the caller's stream failed for a read request: it echoes the epoch and the token.</summary>
    public static Input.UploadFailed UploadFailed(Output.ReadUpload read, Exception cause) =>
        new(read.Epoch, read.Id, read.Token, cause);

    /// <summary>The reason of the one end message the last step delivered to a Job.</summary>
    public EndReason EndReason() => ((End)Of<Output.Deliver>().Single(d => d.Message is End).Message).Reason;

    public string Issued() => Of<Output.Issued>().Single().Id;

    public string SetSource(Source source)
    {
        Feed(new Input.SetSource(source));
        return Issued();
    }

    public static Source Url(bool live = false) => new(new Media.Url("https://example.com/a.jpg"), new SourceOptions(Live: live));

    public static Source UploadOf(UploadContent content) => new(new Media.Upload("image/jpeg", content));

    public static UploadContent Bytes(int length) => UploadContent.FromBytes(new byte[length]);
}
