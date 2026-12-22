using System.Text.Json.Nodes;
using EyePop.Core;
using EyePop.Protocol;
using EyePop.Shell;

namespace EyePop.Tests;

internal sealed class Rig
{
    public FakeTime Time { get; } = new();
    public FakeSockets Sockets { get; } = new();
    public FakeExchange Exchange { get; }
    public Pipeline Pipeline { get; private set; } = null!;
    public static readonly string ApiKey = "sk-test-key-value";

    public Rig() => Exchange = new FakeExchange(Time);

    /// <summary>Moves time once a timer is waiting that this step would fire, so no test guesses how long a task takes to start.</summary>
    public async Task Elapse(TimeSpan by)
    {
        await Eventually.True(() => Time.HasTimerWithin(by));
        Time.Advance(by);
    }

    /// <summary>
    /// Moves time in small steps until the Pipeline has made another connect attempt. The backoff timer is
    /// started by a background task, so a single jump could land before it exists.
    /// </summary>
    public async Task AdvanceUntilConnect()
    {
        var before = Sockets.Attempts;
        var until = DateTime.UtcNow.AddSeconds(5);
        while (Sockets.Attempts == before)
        {
            if (DateTime.UtcNow > until) throw new TimeoutException("the Pipeline made no connect attempt");
            Time.Advance(TimeSpan.FromMilliseconds(500));
            await Task.Delay(2);
        }
    }

    /// <summary>
    /// For a Pipeline whose socket just dropped: waits out the backoff, lets it connect again and answers the
    /// replayed setPop. Returns the new socket, which is open.
    /// </summary>
    public async Task<FakeSocket> ReconnectAsync()
    {
        var index = Sockets.Opened.Count;
        await AdvanceUntilConnect();
        var reopened = await Sockets.Socket(index);
        await Answer(reopened, "setPop");
        return reopened;
    }

    public Dependencies Deps(bool exchange = false, Settings? settings = null) =>
        new(exchange ? Exchange : null, Sockets, Time, () => 0.5, settings ?? new Settings(), TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(5));

    public static ResolvedConfig LocalConfig => ResolvedConfig.Create(new Uri("http://127.0.0.1:9002"), Auth.Anonymous);

    public static Pop EmptyPop => new();

    /// <summary>A single pass on this rig's sockets. Nothing has answered yet.</summary>
    public Run RunOnce(Source source, params Handler[] handlers) =>
        Pipeline.RunOnce(EmptyPop, source, handlers, () => (LocalConfig, Deps()));

    public async Task<(Pipeline, FakeSocket)> Open(bool exchange = false, Settings? settings = null, params Handler[] handlers)
    {
        var connecting = Pipeline.ConnectAsync(Rig.EmptyPop, Rig.LocalConfig, Deps(exchange, settings), default, handlers);
        var socket = await Sockets.Socket(0);
        await Answer(socket, "setPop");
        Pipeline = await connecting;
        return (Pipeline, socket);
    }

    /// <summary>
    /// Returns once the socket has sent every frame the core queued before this call: frames go out in order, so a
    /// getGraph queued after them is sent last. The command stays unanswered.
    /// </summary>
    public static async Task Flushed(Pipeline pipeline, FakeSocket socket)
    {
        var earlier = socket.SentJson.Count(j => Frames.Type(j) == "getGraph");
        _ = pipeline.GetGraphAsync(GraphFormat.Dot).ContinueWith(_ => { });
        await socket.SentOfType("getGraph", earlier);
    }

    public static async Task Answer(FakeSocket socket, string type, int index = 0)
    {
        var command = await socket.SentOfType(type, index);
        socket.Say(new { type = "result", id = command["id"]!.GetValue<string>() });
    }

    public static readonly Source Url = new(new Media.Url("https://example.com/a.jpg"));
    public static readonly Source LiveUrl = new(new Media.Url("rtsp://example.com/cam"), new SourceOptions(Live: true));

    public static string Id(JsonNode command) => command["id"]!.GetValue<string>();

    public static object Prediction(string id, int n) => new { type = "prediction", id, prediction = new { timestamp = n } };
}
