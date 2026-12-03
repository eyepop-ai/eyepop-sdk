using System.Text;
using EyePop.Core;
using EyePop.Protocol;
using Xunit;

namespace EyePop.Tests;

// Random event sequences through the pure core. The seed makes a failure replayable: it is in the message with the events.
public class MachineWaitingRandomTests
{
    private const int Seeds = 2000;
    private const int Steps = 150;

    public static IEnumerable<object[]> SeedsToRun() => Enumerable.Range(1, Seeds).Select(seed => new object[] { seed });

    [Theory]
    [MemberData(nameof(SeedsToRun))]
    public void The_waiting_list_is_never_left_with_nothing_out_and_nothing_armed_and_never_breaks_first_in_first_out(int seed)
    {
        var rng = new Random(seed);
        var log = new StringBuilder();
        var settings = new Settings { WaitingLimit = 4, WaitBound = TimeSpan.FromSeconds(90) };
        var state = State.Initial(settings);
        var elapsed = TimeSpan.Zero;
        var joined = new Dictionary<string, int>();
        var joins = 0;

        void Feed(string name, Input input)
        {
            elapsed += TimeSpan.FromMilliseconds(rng.Next(0, 20_000));
            log.AppendLine($"{elapsed.TotalMilliseconds,9:0} {name}");
            var moment = new Moment(FakeTime.Start + elapsed, rng.Next(0, 9) / 8.0, elapsed);
            var (next, outputs) = Machine.Step(state, input, moment);
            state = next;
            foreach (var queued in outputs.OfType<Output.Deliver>().Where(d => d.Message is Queued))
            {
                joined[queued.JobId] = ++joins;
            }
            Check(state, joined, log, seed);
        }

        Feed("setPop", new Input.SetPop(new Pop(Array.Empty<PopComponent>())));
        Feed("exchanged", new Input.Exchanged(state.Epoch, FakeTime.Start + TimeSpan.FromDays(1)));
        Feed("opened", new Input.Opened(state.Epoch));

        for (var step = 0; step < Steps; step++)
        {
            var (name, input) = Next(rng, state);
            Feed(name, input);
        }
    }

    private static (string Name, Input Input) Next(Random rng, State state)
    {
        if (state.Phase != Phase.Open && rng.Next(10) < 7)
        {
            return Progress(state);
        }
        var ids = state.Sources.Select(s => s.Id).Append("999").ToList();
        string Id() => ids[rng.Next(ids.Count)];
        Input Heard(IMessage message) => new Input.Received(state.Epoch, message);
        switch (rng.Next(15))
        {
            case 0 or 1 or 2:
                var live = rng.Next(5) == 0;
                return ($"setSource live={live}", new Input.SetSource(Session.Url(live)));
            case 3 or 4 or 5:
                var full = Id();
                return ($"queue_full {full}", Heard(new ErrorMessage("queue_full", "full", full)));
            case 6 or 7:
                var taken = Id();
                return ($"result {taken}", Heard(new Result(taken)));
            case 8:
                var busy = Id();
                return ($"overloaded {busy}", Heard(new ErrorMessage("overloaded", "busy", busy)));
            case 9:
                var bad = Id();
                return ($"invalid_request {bad}", Heard(new ErrorMessage("invalid_request", "bad", bad)));
            case 10:
                var stop = Id();
                return ($"cancel {stop}", new Input.StopSource(stop));
            case 11:
                var ended = Id();
                return ($"end {ended}", Heard(new End(ended, rng.Next(2) == 0 ? EndReason.Eos : EndReason.Stopped)));
            case 12:
                return ("socket closes", new Input.Failed(state.Epoch, new Failure.SocketClosed(1001, null)));
            case 13:
                return ("setSource preempt", new Input.SetSource(new Source(new Media.Url("https://example.com/a.jpg"), new SourceOptions { Preempt = true })));
            default:
                return state.Timers.IsEmpty
                    ? ("socket closes", new Input.Failed(state.Epoch, new Failure.SocketClosed(1001, null)))
                    : ("timer", new Input.Elapsed(state.Timers[rng.Next(state.Timers.Count)].Id));
        }
    }

    // What the shell does to bring the connection back.
    private static (string Name, Input Input) Progress(State state) => state.Phase switch
    {
        Phase.BackingOff => ("backoff runs out", new Input.Elapsed(state.Timers.First(t => t.Kind is TimerKind.Backoff).Id)),
        Phase.Connecting => ("opened", new Input.Opened(state.Epoch)),
        _ => ("setSource", new Input.SetSource(Session.Url())),
    };

    private static void Check(State state, Dictionary<string, int> joined, StringBuilder log, int seed)
    {
        void Fail(string what) => Assert.Fail($"seed {seed}: {what}\n{log}");

        if (state.Waiting.Select(w => w.Id).Distinct().Count() != state.Waiting.Count)
        {
            Fail("a source is in the waiting list twice");
        }
        if (state.Waiting.Any(w => state.Sources.All(s => s.Id != w.Id)))
        {
            Fail("a waiting source is not an open source");
        }
        if (state.Probe is { } probe && state.Waiting.All(w => w.Id != probe))
        {
            Fail("the probe is not in the waiting list");
        }
        // The flag says a resend is unanswered and the head waits for it. A waiting source is sent only as the probe, which has its own gate.
        if (state.Waiting.Any(w => state.Sources.First(s => s.Id == w.Id).SentAgain))
        {
            Fail("a source in the waiting list is marked as sent again");
        }
        if (state.Phase == Phase.Open && !state.Waiting.IsEmpty && state.Probe is null
            && !state.Sources.Any(s => s.SentAgain) && !state.Timers.Any(t => t.Kind is TimerKind.Waiting))
        {
            Fail("the waiting list is not empty, the socket is open, nothing is out and no timer is armed");
        }
        var order = state.Waiting
            .Where(w => state.Sources.First(s => s.Id == w.Id) is { Accepted: false })
            .Select(w => joined[w.Id])
            .ToList();
        if (!order.SequenceEqual(order.Order()))
        {
            Fail($"sources the server never accepted are out of order in the list: {string.Join(",", state.Waiting.Select(w => w.Id))}");
        }
    }
}
