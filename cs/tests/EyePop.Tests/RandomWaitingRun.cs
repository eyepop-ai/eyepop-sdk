using System.Buffers.Binary;
using System.Text;
using System.Text.Json.Nodes;
using EyePop.Core;
using EyePop.Protocol;
using Xunit;

namespace EyePop.Tests;

/// <summary>
/// Feeds random events through the pure core, standing in for the shell and for a server that is legal: it answers
/// only a setSource that is out on the socket, and ends only a source it accepted. With <c>repeatsAnswers</c> it also
/// repeats answers it already gave, which a server never does. After every event it asks <c>violation</c> what, if
/// anything, the core got wrong, and fails the test with the seed and the event log so the run can be replayed.
/// </summary>
internal sealed class RandomWaitingRun
{
    private const int Steps = 150;

    private readonly int seed;
    private readonly bool repeatsAnswers;
    private readonly Func<RandomWaitingRun, string?> violation;
    private readonly Random rng;
    private readonly StringBuilder log = new();
    private State state = State.Initial(new Settings { WaitingLimit = 4, WaitBound = TimeSpan.FromSeconds(90) });
    private TimeSpan elapsed = TimeSpan.Zero;
    private readonly Dictionary<string, int> joined = new();
    private int joins;

    // Per socket: the setSource frames sent and not yet answered, the sources the server accepted and has not ended, the answers it gave.
    private int socket;
    private readonly HashSet<string> outstanding = new();
    private readonly HashSet<string> accepted = new();
    private readonly List<IMessage> answered = new();
    private readonly List<Output.ReadUpload> reads = new();

    public RandomWaitingRun(int seed, bool repeatsAnswers, Func<RandomWaitingRun, string?> violation)
    {
        this.seed = seed;
        this.repeatsAnswers = repeatsAnswers;
        this.violation = violation;
        rng = new Random(seed);
    }

    public State State => state;

    /// <summary>The order in which the core queued each source.</summary>
    public IReadOnlyDictionary<string, int> JoinOrder => joined;

    /// <summary>Set when the last event made the core send a setSource that was already out on the socket.</summary>
    public string? DoubleSend { get; private set; }

    /// <summary>Whether a setSource for this source is on the socket, or is a whole upload read the shell has yet to answer.</summary>
    public bool IsBeingSent(string id) =>
        outstanding.Contains(id) || reads.Any(r => r.Whole && r.Id == id && r.Epoch == state.Epoch);

    public void Go()
    {
        Feed("setPop", new Input.SetPop(new Pop(Array.Empty<PopComponent>())));
        Feed("exchanged", new Input.Exchanged(state.Epoch, FakeTime.Start + TimeSpan.FromDays(1)));
        Feed("opened", new Input.Opened(state.Epoch));
        for (var step = 0; step < Steps; step++)
        {
            var (name, input) = Next();
            Feed(name, input);
        }
    }

    private void Feed(string name, Input input)
    {
        DoubleSend = null;
        elapsed += TimeSpan.FromMilliseconds(rng.Next(0, 20_000));
        log.AppendLine($"{elapsed.TotalMilliseconds,9:0} {name}");
        var moment = new Moment(FakeTime.Start + elapsed, rng.Next(0, 9) / 8.0, elapsed);
        var (next, outputs) = Machine.Step(state, input, moment);
        state = next;
        if (state.Epoch != socket)
        {
            socket = state.Epoch;
            outstanding.Clear();
            accepted.Clear();
            answered.Clear();
        }
        if (input is Input.Received { Message: var heard })
        {
            Hear(heard);
        }
        foreach (var queued in outputs.OfType<Output.Deliver>().Where(d => d.Message is Queued))
        {
            joined[queued.RunId] = ++joins;
        }
        reads.AddRange(outputs.OfType<Output.ReadUpload>());
        reads.RemoveAll(r => !state.Uploads.Any(u => u.Id == r.Id && u.Token == r.Token));
        foreach (var send in outputs.OfType<Output.Send>())
        {
            if (SetSourceId(send.Frame) is { } id)
            {
                log.AppendLine($"          sent setSource {id}");
                if (!outstanding.Add(id))
                {
                    DoubleSend = $"setSource {id} is sent a second time on one socket with no answer between";
                }
            }
        }
        if (violation(this) is { } wrong)
        {
            Assert.Fail($"seed {seed}: {wrong}\n{log}");
        }
    }

    // An answer to a send ends its wait; a result also means the server holds the source until it ends.
    private void Hear(IMessage message)
    {
        switch (message)
        {
            case Result result:
                outstanding.Remove(result.Id);
                accepted.Add(result.Id);
                break;
            case ErrorMessage { Id: { } id }:
                outstanding.Remove(id);
                break;
            case End end:
                outstanding.Remove(end.Id);
                accepted.Remove(end.Id);
                break;
        }
        if (message is Result or ErrorMessage { Id: not null })
        {
            answered.Add(message);
        }
    }

    private static string? SetSourceId(Frame frame)
    {
        var json = frame switch
        {
            TextFrame text => text.Text,
            BinaryFrame { Bytes.Span: [2, ..] } binary => Encoding.UTF8.GetString(binary.Bytes.Span.Slice(5, BinaryPrimitives.ReadInt32BigEndian(binary.Bytes.Span.Slice(1, 4)))),
            _ => null,
        };
        return json is not null && JsonNode.Parse(json) is { } node && Frames.Type(node) == "setSource" ? (string)node["id"]! : null;
    }

    private (string Name, Input Input) Next()
    {
        if (state.Phase != Phase.Open && rng.Next(10) < 7)
        {
            return Progress();
        }
        var open = state.Sources.Select(s => s.Id).ToList();
        string Pick(IReadOnlyCollection<string> ids) => ids.ElementAt(rng.Next(ids.Count));
        Input Heard(IMessage message) => new Input.Received(state.Epoch, message);
        var preempting = state.Sources.Where(s => s.Source.Options.Preempt).Select(s => s.Id).ToHashSet();
        var refusable = outstanding.Where(id => !preempting.Contains(id)).ToList();

        if (repeatsAnswers && answered.Count > 0 && rng.Next(4) == 0)
        {
            var again = answered[rng.Next(answered.Count)];
            return ($"again {again}", Heard(again));
        }
        if (repeatsAnswers && !state.Waiting.IsEmpty && rng.Next(6) == 0)
        {
            var waiter = state.Waiting.Waiters[rng.Next(state.Waiting.Count)].Id;
            return ($"overloaded {waiter} (waiting)", Heard(new ErrorMessage("overloaded", "busy", waiter)));
        }
        switch (rng.Next(21))
        {
            case 0 or 1 or 2:
                var live = rng.Next(5) == 0;
                return ($"setSource live={live}", new Input.SetSource(Session.Url(live)));
            case 3:
                return ("setSource upload of bytes", new Input.SetSource(Session.UploadOf(Session.Bytes(rng.Next(1, 100)))));
            case 4:
                return ("setSource upload read whole", new Input.SetSource(Session.UploadOf(UploadContent.FromStream(() => new MemoryStream(), 10))));
            case 5:
                return ("setSource upload in chunks", new Input.SetSource(Session.UploadOf(UploadContent.FromStream(() => new MemoryStream()))));
            case 6 or 7 or 8 when refusable.Count > 0:
                var full = Pick(refusable);
                return ($"queue_full {full}", Heard(new ErrorMessage("queue_full", "full", full)));
            case 9 or 10 when outstanding.Count > 0:
                var taken = Pick(outstanding);
                return ($"result {taken}", Heard(new Result(taken)));
            case 11 when outstanding.Count > 0:
                var busy = Pick(outstanding);
                return ($"overloaded {busy}", Heard(new ErrorMessage("overloaded", "busy", busy)));
            case 12 when outstanding.Count > 0:
                var bad = Pick(outstanding);
                return ($"invalid_request {bad}", Heard(new ErrorMessage("invalid_request", "bad", bad)));
            case 13 when open.Count > 0:
                var stop = Pick(open);
                return ($"cancel {stop}", new Input.StopSource(stop));
            case 14 when accepted.Count > 0:
                var ended = Pick(accepted);
                return ($"end {ended}", Heard(new End(ended, rng.Next(2) == 0 ? EndReason.Eos : EndReason.Stopped)));
            case 15:
                return ("socket closes", new Input.Failed(state.Epoch, new Failure.SocketClosed(1001, null)));
            case 16:
                return ("setSource preempt", new Input.SetSource(new Source(new Media.Url("https://example.com/a.jpg"), new SourceOptions { Preempt = true })));
            case 17 when reads.Count > 0:
                var read = reads[rng.Next(reads.Count)];
                reads.Remove(read);
                return rng.Next(5) == 0
                    ? ($"upload failed {read.Id}", Session.UploadFailed(read, new IOException("read failed")))
                    : ($"upload read {read.Id} whole={read.Whole}", Session.Reply(read, new byte[Math.Min(read.Count, 10)], last: rng.Next(3) == 0));
            case 18 when accepted.Count > 0:
                var credited = Pick(accepted);
                return ($"credit {credited}", Heard(new Credit(credited, 64)));
            default:
                return state.Timers.Armed.IsEmpty
                    ? ("socket closes", new Input.Failed(state.Epoch, new Failure.SocketClosed(1001, null)))
                    : ("timer", new Input.Elapsed(state.Timers.Armed[rng.Next(state.Timers.Armed.Count)].Id));
        }
    }

    // What the shell does to bring the connection back.
    private (string Name, Input Input) Progress() => state.Phase switch
    {
        Phase.BackingOff => ("backoff runs out", new Input.Elapsed(state.Timers.Armed.First(t => t.Kind is TimerKind.Backoff).Id)),
        Phase.Connecting => ("opened", new Input.Opened(state.Epoch)),
        _ => ("setSource", new Input.SetSource(Session.Url())),
    };
}
