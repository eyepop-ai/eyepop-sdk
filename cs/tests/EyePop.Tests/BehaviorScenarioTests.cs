using System.Text.Json.Nodes;
using EyePop.Core;
using EyePop.Protocol;
using Xunit;

namespace EyePop.Tests;

// Replays protocol/examples/scenarios.json: step transcripts of Machine.Step, the pure core.
public class BehaviorScenarioTests
{

    public static IEnumerable<object[]> Cases() => BehaviorFixtures.Names("scenarios.json");

    [Theory]
    [MemberData(nameof(Cases))]
    public void A_scenario_has_its_stated_outputs_and_state_at_every_step(string name) => BehaviorFixtures.Replay("scenarios.json", name, Problem);

    private static string? Problem(JsonNode scenario)
    {
        var scenarios = BehaviorFixtures.Load("scenarios.json");
        var chain = new List<JsonNode> { scenario };
        var seen = new HashSet<string> { scenario["name"]!.GetValue<string>() };
        while (chain[0]["after"]?.GetValue<string>() is { } after)
        {
            if (!seen.Add(after))
            {
                return $"{scenario["name"]!.GetValue<string>()}: after leads back to {after}";
            }
            chain.Insert(0, scenarios.Single(s => s!["name"]!.GetValue<string>() == after)!);
        }
        var settings = chain.Select(s => s["settings"]).LastOrDefault(s => s is not null);
        var replay = new Replay(settings is null ? new Settings() : SettingsOf(settings));

        foreach (var s in chain)
        {
            var steps = s["steps"]!.AsArray();
            for (var i = 0; i < steps.Count; i++)
            {
                if (replay.Step(steps[i]!) is { } problem)
                {
                    return $"{s["name"]!.GetValue<string>()}, step {i + 1}: {problem}";
                }
            }
        }
        return null;
    }

    private static Settings SettingsOf(JsonNode s)
    {
        var defaults = new Settings();
        TimeSpan Ms(string key, TimeSpan fallback) => s[key] is { } v ? TimeSpan.FromMilliseconds(v.GetValue<long>()) : fallback;
        return new Settings
        {
            InitialDelay = Ms("initialMs", defaults.InitialDelay),
            CapDelay = Ms("capMs", defaults.CapDelay),
            HealthyDuration = Ms("healthyMs", defaults.HealthyDuration),
            GiveUpDuration = Ms("giveUpMs", defaults.GiveUpDuration),
            TokenMargin = Ms("refreshMs", defaults.TokenMargin),
            Liveness = Ms("silentMs", defaults.Liveness),
            WaitingLimit = s["waitingLimit"]?.GetValue<int>() ?? defaults.WaitingLimit,
            WaitBound = Ms("waitBoundMs", defaults.WaitBound),
        };
    }

    // One replay of a chain of scenarios: the state, the clocks and what the shell would remember (timer ids, the latest read of each upload).
    private sealed class Replay(Settings settings)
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
            var moment = new Moment(FakeTime.Start + TimeSpan.FromMilliseconds(atMs + wallJumpMs), step["random"]?.GetValue<double>() ?? 0.5, TimeSpan.FromMilliseconds(atMs));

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
                case "getGraph": return new Input.GetGraph(GetGraphFormat.Dot);
                case "quit": return new Input.Quit();
                case "message": return new Input.Received(Epoch(), MessageWire.Decode(input["message"]));
                case "failed": return new Input.Failed(Epoch(), BehaviorFixtures.FailureOf(input["failure"]!));
                case "exchanged": return new Input.Exchanged(Epoch(), moment.Now + TimeSpan.FromMilliseconds(input["expiresInMs"]!.GetValue<long>()));
                case "opened": return new Input.Opened(Epoch());
                case "reading": return new Input.Reading(Epoch());
                case "malformed": return new Input.Malformed(Epoch(), "not JSON");
                case "elapsed": return new Input.Elapsed(timerIds[input["timer"]!.GetValue<string>()]);
                case "uploadFailed":
                    var read = reads[input["id"]!.GetValue<string>()];
                    return new Input.UploadFailed(read.Epoch, read.Id, read.Token, new IOException("the caller's stream failed"));
                case var other: throw new InvalidOperationException($"unknown input kind {other}");
            }
        }

        private static Source SourceOf(JsonNode input)
        {
            Media media = input["group"] is JsonArray group
                ? new Media.Group(group.Select(member => MemberOf(member!)).ToList())
                : MemberOf(input);
            return new Source(media, new SourceOptions(Live: input["live"]?.GetValue<bool>() ?? false) { Preempt = input["preempt"]?.GetValue<bool>() ?? false });
        }

        private static Media.Member MemberOf(JsonNode input) =>
            input["upload"] is { } upload
                ? new Media.Upload(upload["contentType"]!.GetValue<string>(), UploadContent.FromStream(() => new MemoryStream(), upload["length"]?.GetValue<long>()))
                : new Media.Url("https://example.com/a.jpg");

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
                        // A timer the same step cancelled is not in the state any more. It has no name a scenario can use, so no scenario can elapse it.
                        if (state.Timers.Armed.FirstOrDefault(x => x.Id == t.Id) is { } armed)
                        {
                            timerNames[t.Id] = TimerName(armed.Kind);
                            timerIds[timerNames[t.Id]] = t.Id;
                        }
                        else
                        {
                            timerNames[t.Id] = "a timer cancelled in the step that armed it";
                        }
                        break;
                }
            }
        }

        private static string TimerName(TimerKind kind) => kind switch
        {
            TimerKind.Backoff => "backoff",
            TimerKind.Liveness => "liveness",
            TimerKind.Waiting => "waiting",
            TimerKind.Resend r => $"resend:{r.SourceId}",
            _ => throw new InvalidOperationException("TimerKind is a closed hierarchy"),
        };

        private JsonNode Project(Output output) => output switch
        {
            Output.Send { Frame: TextFrame text } => new JsonObject { ["kind"] = "send", ["command"] = JsonNode.Parse(text.Text) },
            Output.ReadUpload r => new JsonObject { ["kind"] = "readUpload", ["id"] = r.Id, ["whole"] = r.Whole, ["count"] = r.Count },
            Output.Deliver d => new JsonObject { ["kind"] = "deliver", ["run"] = d.RunId, ["message"] = d.Message.ToJson() },
            Output.CloseRun c => new JsonObject { ["kind"] = "closeRun", ["run"] = c.RunId, ["error"] = ErrorOf(c), ["fromCaller"] = c.FromCaller },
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
        private static JsonNode? ErrorOf(Output.CloseRun c) => c.Error switch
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
                Phase.Closed => "closed",
                var other => throw new InvalidOperationException($"no name for phase {other}"),
            },
            ["epoch"] = state.Epoch,
            ["reconnects"] = state.Diagnostics.Reconnects,
            ["lastError"] = state.Diagnostics.LastError is EyePopException e ? Cause(e) : null,
            ["timers"] = new JsonArray(state.Timers.Armed.Select(t => (JsonNode)TimerName(t.Kind)).ToArray()),
            ["waiting"] = new JsonArray(state.Waiting.Waiters.Select(w => (JsonNode)w.Id).ToArray()),
            ["sources"] = new JsonArray(state.Sources.Select(s => (JsonNode)new JsonObject
            {
                ["id"] = s.Id,
                ["cancelled"] = s.Stop is StopCause.Cancelled,
                ["stopping"] = s.Stopping,
                ["awaitingResend"] = s.Send == SendState.AwaitingResend,
            }).ToArray()),
        };
    }

    // Each written item takes a distinct output that it matches, and the lengths agree. The sends and the items flagged ordered must
    // take outputs in the order written relative to each other; the other items may take any output. Backtracking, so a less specific
    // item that takes the output a more specific one needs does not fail a correct core.
    private static bool OutMatches(JsonArray want, JsonArray got) =>
        want.Count == got.Count && Assign(want.Select(Item).ToList(), got, 0, new bool[got.Count], -1);

    private static (JsonNode Item, bool Ordered) Item(JsonNode? written)
    {
        var item = written!.DeepClone().AsObject();
        var ordered = item.Remove("ordered") || item["kind"]!.GetValue<string>() == "send";
        return (item, ordered);
    }

    private static bool Assign(List<(JsonNode Item, bool Ordered)> want, JsonArray got, int next, bool[] used, int lastOrdered)
    {
        if (next == want.Count)
        {
            return true;
        }
        for (var i = want[next].Ordered ? lastOrdered + 1 : 0; i < got.Count; i++)
        {
            if (used[i] || !Matches(want[next].Item, got[i]))
            {
                continue;
            }
            used[i] = true;
            if (Assign(want, got, next + 1, used, want[next].Ordered ? i : lastOrdered))
            {
                return true;
            }
            used[i] = false;
        }
        return false;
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
