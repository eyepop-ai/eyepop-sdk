using System.Text.Json.Nodes;
using EyePop.Core;
using EyePop.Protocol;
using Xunit;

namespace EyePop.Tests;

internal static class Frames
{
    public static string Type(JsonNode node) => node["type"]!.GetValue<string>();
}

internal static class OutputExtensions
{
    public static EyePopException Cause(this Output.CloseRun closed) => Assert.IsType<EyePopException>(closed.Error);
}

internal sealed class Session
{
    public State State { get; private set; }
    public DateTimeOffset Now { get; private set; } = FakeTime.Start;

    private TimeSpan Monotonic { get; set; }

    public List<Output> Out { get; private set; } = new();

    public Session(State? state = null) => State = state ?? State.Initial(new Settings());

    /// <summary>A session whose socket is open, with a token that lasts an hour, and whose pop (an empty one) has applied. Run ids continue from "2".</summary>
    public static Session Opened()
    {
        var session = new Session()
            .Feed(new Input.SetPop(new Protocol.Pop([])))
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

    public Session Heard(IMessage message, double advanceSeconds = 0, double random = 0.5) =>
        Feed(new Input.Received(State.Epoch, message), advanceSeconds, random);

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

    public static Input.UploadFailed UploadFailed(Output.ReadUpload read, Exception cause) =>
        new(read.Epoch, read.Id, read.Token, cause);

    public EndMessageReason EndReason() => ((EndMessage)Of<Output.Deliver>().Single(d => d.Message is EndMessage).Message).Reason;

    public string Issued() => Of<Output.Issued>().Single().Id;

    public string SetSource(Source source)
    {
        Feed(new Input.SetSource(source));
        return Issued();
    }

    public static Source UrlSource(bool live = false) => new(new Url("https://example.com/a.jpg"), Live: live);

    public static Source UploadOf(Upload upload) => new(upload);

    public static Upload Streamed(long? length = null) => new("image/jpeg", () => new MemoryStream(), length);

    public static Upload Bytes(int length) => new("image/jpeg", new byte[length]);
}
