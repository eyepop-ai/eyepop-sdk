using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using EyePop.Protocol;
using Xunit;

namespace EyePop.Tests;

/// <summary>The public entry points, which read the process environment. No other class changes it.</summary>
public sealed class PublicApiTests : LoopbackServer
{
    private static readonly Pop People = new(new Ability("eyepop.person:latest"));
    private static readonly Source Image = new(new Url("https://example.com/a.jpg"));

    private readonly Dictionary<string, string?> _before = new();

    private void SetEnvironment(string name, string? value)
    {
        _before.TryAdd(name, Environment.GetEnvironmentVariable(name));
        Environment.SetEnvironmentVariable(name, value);
    }

    protected override void Restore()
    {
        foreach (var (name, value) in _before) Environment.SetEnvironmentVariable(name, value);
    }

    /// <summary>Points the environment at a server that applies every pop, and answers every source with one prediction and its end.</summary>
    private void ServeFromTheEnvironment()
    {
        ServeInBackground(async stopping =>
        {
            while (true)
            {
                var context = await Listener.GetContextAsync();
                var socket = (await context.AcceptWebSocketAsync("eyepop.v1")).WebSocket;
                try
                {
                    await Serve(socket, stopping);
                }
                catch (WebSocketException)
                {
                    // The SDK drops the connection once quit is sent, which can overtake the frame.
                }
            }
        });
        SetEnvironment("EYEPOP_ENV", "local");
        SetEnvironment("EYEPOP_API_KEY", null);
        SetEnvironment("EYEPOP_URL", ServerUrl.ToString());
    }

    private static async Task Serve(WebSocket socket, CancellationToken stopping)
    {
        var buffer = new byte[64 * 1024];
        while (true)
        {
            var received = await socket.ReceiveAsync(buffer, stopping);
            var command = JsonNode.Parse(Encoding.UTF8.GetString(buffer, 0, received.Count))!;
            if (Frames.Type(command) == "quit") return;
            var id = Rig.Id(command);
            object[] answers = Frames.Type(command) switch
            {
                "setPop" => [new { type = "result", id }],
                "setSource" => [Rig.Prediction(id, 1), new { type = "end", id, reason = "eos" }],
                _ => [],
            };
            foreach (var answer in answers)
            {
                await socket.SendAsync(JsonSerializer.SerializeToUtf8Bytes(answer), WebSocketMessageType.Text, true, stopping);
            }
        }
    }

    [Fact]
    public async Task ConnectAsync_takes_from_the_environment_what_its_Config_leaves_unset_when_it_connects()
    {
        var config = new Config();
        var opened = false;
        ServeFromTheEnvironment();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));

        await using var pipeline = await Pipeline.ConnectAsync(People, config, [Handler.On<OpenedEvent>(_ => { opened = true; })], timeout.Token);

        Assert.Equal(PipelineState.Open, pipeline.Status().State);
        Assert.True(opened);
    }

    [Fact]
    public async Task ConnectAsync_stops_when_its_token_is_cancelled()
    {
        ServeFromTheEnvironment();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Pipeline.ConnectAsync(People, cancellationToken: new CancellationToken(canceled: true)));
    }

    [Fact]
    public async Task A_wrong_environment_fails_ConnectAsync_with_InvalidConfig()
    {
        SetEnvironment("EYEPOP_ENV", "no-such-environment");

        var error = await Assert.ThrowsAsync<EyePopException>(() => Pipeline.ConnectAsync(People));

        Assert.Equal(ErrorKind.InvalidConfig, error.Kind);
    }

    [Fact]
    public async Task RunOnce_reads_the_environment_and_runs_one_source()
    {
        ServeFromTheEnvironment();
        var handled = 0;
        var timestamps = new List<long?>();

        await foreach (var prediction in Pipeline.RunOnce(People, Image, handlers: [Handler.On<PredictionMessage>(_ => { handled++; })]))
        {
            timestamps.Add(prediction.Timestamp);
        }

        Assert.Equal([1L], timestamps);
        Assert.Equal(1, handled);
    }
}
