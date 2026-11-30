using System.Text.Json.Nodes;
using EyePop.Core;
using EyePop.Protocol;
using Xunit;

namespace EyePop.Tests;

// Replays protocol/examples/scenarios.json: step transcripts of Machine.Step, the pure core. See the Behaviour fixtures section of protocol/README.md.
public class BehaviorScenarioTests
{
    private static readonly DateTimeOffset Start = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    public static IEnumerable<object[]> Cases() => BehaviorFixtures.Names("scenarios.json");

    [Theory]
    [MemberData(nameof(Cases))]
    public void A_scenario_has_its_stated_outputs_and_state_at_every_step(string name) => BehaviorFixtures.Replay("scenarios.json", name, Problem);

    private static string? Problem(JsonNode scenario)
    {
        var scenarios = BehaviorFixtures.Load("scenarios.json");
        var chain = new List<JsonNode> { scenario };
        while (chain[0]["after"]?.GetValue<string>() is { } after)
        {
            chain.Insert(0, scenarios.Single(s => s!["name"]!.GetValue<string>() == after)!);
        }
        var settings = chain.Select(s => s["settings"]).LastOrDefault(s => s is not null);
        var run = new Run(settings is null ? new Settings() : SettingsOf(settings));

        foreach (var s in chain)
        {
            var steps = s["steps"]!.AsArray();
            for (var i = 0; i < steps.Count; i++)
            {
                if (run.Step(steps[i]!) is { } problem)
                {
                    return $"{s["name"]!.GetValue<string>()}, step {i + 1}: {problem}";
                }
            }
        }
        return null;
    }

    private static Settings SettingsOf(JsonNode s)
    {
        TimeSpan? Ms(string key) => s[key] is { } v ? TimeSpan.FromMilliseconds(v.GetValue<long>()) : null;
        return new Settings(Ms("initialMs"), Ms("capMs"), Ms("healthyMs"), Ms("giveUpMs"), Ms("refreshMs"), Ms("silentMs"));
    }

    // One replay of a chain of scenarios: the state, the clocks and what the shell would remember (timer ids, the latest read of each upload).
    private sealed class Run(Settings settings)
    {
        private State state = State.Initial(settings);
        private long atMs;
        private long wallJumpMs;
        private int epoch;
        private readonly Dictionary<int, string> timerNames = new();
        private readonly Dictionary<string, int> timerIds = new();
        private readonly Dictionary<string, Output.ReadUpload> reads = new();

        public string? Step(JsonNode step)
        {
            atMs = step["atMs"]?.GetValue<long>() ?? atMs;
            wallJumpMs += step["wallJumpMs"]?.GetValue<long>() ?? 0;
            var moment = new Moment(Start + TimeSpan.FromMilliseconds(atMs + wallJumpMs), step["random"]?.GetValue<double>() ?? 0.5, TimeSpan.FromMilliseconds(atMs));

            var (next, outputs) = Machine.Step(state, InputOf(step["in"]!, moment), moment);
            state = next;
            Remember(outputs);

            var got = new JsonArray(outputs.Select(Project).ToArray());
            var want = step["out"]!.AsArray();
            if (!OutMatches(want, got))
            {
                return $"out is {got.ToJsonString()}, want {want.ToJsonString()}";
            }
            var shown = Shown();
            return step["state"] is { } wantState && !Matches(wantState, shown) ? $"state is {shown.ToJsonString()}, want {wantState.ToJsonString()}" : null;
        }

        private Input InputOf(JsonNode input, Moment moment)
        {
            int Epoch() => input["epoch"]?.GetValue<int>() ?? epoch;
            switch (input["kind"]!.GetValue<string>())
            {
                case "setPop": return new Input.SetPop(Pop.FromJson(input["pop"]));
                case "setSource": return new Input.SetSource(SourceOf(input));
                case "stopSource": return new Input.StopSource(input["id"]!.GetValue<string>());
                case "ping": return new Input.Ping();
                case "quit": return new Input.Quit();
                case "message": return new Input.Received(Epoch(), MessageWire.Decode(input["message"]));
                case "failed": return new Input.Failed(Epoch(), BehaviorFixtures.FailureOf(input["failure"]!));
                case "exchanged": return new Input.Exchanged(Epoch(), moment.Now + TimeSpan.FromMilliseconds(input["expiresInMs"]!.GetValue<long>()));
                case "opened": return new Input.Opened(Epoch());
                case "reading": return new Input.Reading(Epoch());
                case "elapsed": return new Input.Elapsed(timerIds[input["timer"]!.GetValue<string>()]);
                case "uploadFailed":
                    var read = reads[input["id"]!.GetValue<string>()];
                    return new Input.UploadFailed(read.Epoch, read.Id, read.Token, new IOException("the caller's stream failed"));
                case var other: throw new InvalidOperationException($"unknown input kind {other}");
            }
        }

        private static Source SourceOf(JsonNode input)
        {
            Media media = input["upload"] is { } upload
                ? new Media.Upload(upload["contentType"]!.GetValue<string>(), UploadContent.FromStream(() => new MemoryStream(), upload["length"]?.GetValue<long>()))
                : new Media.Url("https://example.com/a.jpg");
            return new Source(media, new SourceOptions(Live: input["live"]?.GetValue<bool>() ?? false));
        }

        private void Remember(IReadOnlyList<Output> outputs)
        {
            foreach (var output in outputs)
            {
                switch (output)
                {
                    case Output.Connect c:
                        epoch = c.Epoch;
                        break;
                    case Output.ReadUpload r:
                        reads[r.Id] = r;
                        break;
                    case Output.StartTimer t:
                        var name = TimerName(state.Timers.First(x => x.Id == t.Id).Kind);
                        timerNames[t.Id] = name;
                        timerIds[name] = t.Id;
                        break;
                }
            }
        }

        private static string TimerName(TimerKind kind) => kind switch
        {
            TimerKind.Backoff => "backoff",
            TimerKind.Liveness => "liveness",
            TimerKind.Resend r => $"resend:{r.SourceId}",
            _ => throw new InvalidOperationException("TimerKind is a closed hierarchy"),
        };

        private JsonNode Project(Output output) => output switch
        {
            Output.Send { Frame: TextFrame text } => new JsonObject { ["kind"] = "send", ["command"] = JsonNode.Parse(text.Text) },
            Output.Send { Frame: BinaryFrame binary } => new JsonObject { ["kind"] = "send", ["binary"] = binary.Bytes.Span[0] == 1 ? "chunk" : "combined" },
            Output.ReadUpload r => new JsonObject { ["kind"] = "readUpload", ["id"] = r.Id, ["whole"] = r.Whole, ["count"] = r.Count },
            Output.Deliver d => new JsonObject { ["kind"] = "deliver", ["job"] = d.JobId, ["message"] = d.Message.ToJson() },
            Output.CloseJob c => new JsonObject { ["kind"] = "closeJob", ["job"] = c.JobId, ["error"] = ErrorOf(c), ["fromCaller"] = c.FromCaller },
            Output.Issued i => new JsonObject { ["kind"] = "issued", ["id"] = i.Id },
            Output.Completed c => new JsonObject { ["kind"] = "completed", ["command"] = c.CommandId, ["result"] = c.Result.DeepClone() },
            Output.CommandFailed f => new JsonObject { ["kind"] = "commandFailed", ["command"] = f.CommandId, ["error"] = Cause(f.Error) },
            Output.Connect c => new JsonObject { ["kind"] = "connect", ["epoch"] = c.Epoch, ["exchange"] = c.Exchange },
            Output.Accept a => new JsonObject { ["kind"] = "accept", ["epoch"] = a.Epoch },
            Output.GoIdle g => new JsonObject { ["kind"] = "goIdle", ["socketFailed"] = g.SocketFailed },
            Output.CloseSocket => new JsonObject { ["kind"] = "closeSocket" },
            Output.StartTimer t => new JsonObject { ["kind"] = "startTimer", ["timer"] = timerNames[t.Id], ["delayMs"] = (long)t.Delay.TotalMilliseconds },
            Output.CancelTimer t => new JsonObject { ["kind"] = "cancelTimer", ["timer"] = timerNames[t.Id] },
            _ => throw new InvalidOperationException($"no projection for {output.GetType().Name}"),
        };

        // fromCaller: the failure is the caller's own stream, not an SDK error, so there is no cause to compare. Any other error that is
        // not an SDK one is a bug, and shows as a kind no fixture can write.
        private static JsonNode? ErrorOf(Output.CloseJob c) => c.Error switch
        {
            _ when c.FromCaller => null,
            null => null,
            EyePopException e => Cause(e),
            var other => new JsonObject { ["kind"] = $"not an SDK error: {other.GetType().Name}" },
        };

        private static JsonNode Cause(EyePopException e) =>
            new JsonObject { ["kind"] = e.Kind.ToWire(), ["status"] = e.Status, ["closeCode"] = e.CloseCode, ["error"] = e.Error };

        private JsonNode Shown() => new JsonObject
        {
            ["phase"] = state.Phase switch
            {
                Phase.Idle => "idle",
                Phase.Connecting => "connecting",
                Phase.BackingOff => "backingOff",
                Phase.Open => "open",
                _ => "closed",
            },
            ["epoch"] = state.Epoch,
            ["reconnects"] = state.Reconnects,
            ["timers"] = new JsonArray(state.Timers.Select(t => (JsonNode)TimerName(t.Kind)).ToArray()),
            ["sources"] = new JsonArray(state.Sources.Select(s => (JsonNode)new JsonObject
            {
                ["id"] = s.Id,
                ["cancelled"] = s.Cancelled,
                ["stopping"] = s.Stopping,
                ["awaitingResend"] = s.AwaitingResend,
            }).ToArray()),
        };
    }

    // The sends are matched in the order written, since the order of the wire is the contract. Every other output is matched as a
    // multiset, first fit in the order written: each written item takes a distinct output, and the lengths agree.
    private static bool OutMatches(JsonArray want, JsonArray got)
    {
        static bool IsSend(JsonNode? o) => o!["kind"]!.GetValue<string>() == "send";
        var wantSends = want.Where(IsSend).ToList();
        var gotSends = got.Where(IsSend).ToList();
        if (want.Count != got.Count || wantSends.Count != gotSends.Count || wantSends.Zip(gotSends).Any(p => !Matches(p.First, p.Second)))
        {
            return false;
        }
        var unused = got.Where(o => !IsSend(o)).ToList();
        foreach (var w in want.Where(o => !IsSend(o)))
        {
            var index = unused.FindIndex(g => Matches(w, g));
            if (index < 0)
            {
                return false;
            }
            unused.RemoveAt(index);
        }
        return true;
    }

    // The expected value is matched as a subset of the actual one: an object by the keys it writes, an array element by element (same length), a null by null or absence.
    private static bool Matches(JsonNode? want, JsonNode? got) => want switch
    {
        null => got is null,
        JsonObject o => got is JsonObject g && o.All(p => Matches(p.Value, g[p.Key])),
        JsonArray a => got is JsonArray g && a.Count == g.Count && a.Zip(g).All(p => Matches(p.First, p.Second)),
        _ => got is not null && want.ToJsonString() == got.ToJsonString(),
    };
}
