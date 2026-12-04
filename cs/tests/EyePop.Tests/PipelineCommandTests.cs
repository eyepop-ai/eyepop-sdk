using EyePop.Protocol;
using Xunit;
using static EyePop.Tests.Rig;
using static EyePop.Tests.Frames;
using static EyePop.Tests.PipelineTestReading;

namespace EyePop.Tests;

/// <summary>A command completes on the answer to its own id.</summary>
public class PipelineCommandTests
{
    [Fact]
    public async Task Commands_complete_on_their_own_answer()
    {
        var rig = new Rig();
        var (pipeline, socket) = await rig.Open();

        var ping = pipeline.PingAsync();
        var graph = pipeline.GetGraphAsync(GraphFormat.Dot);
        var pingFrame = await socket.SentOfType("ping");
        var graphFrame = await socket.SentOfType("getGraph");
        Assert.False(ping.IsCompleted);
        socket.Say(new { type = "result", id = Rig.Id(graphFrame), graph = "digraph {}" });
        socket.Say(new { type = "pong", id = Rig.Id(pingFrame) });

        await ping;
        Assert.Equal("digraph {}", (await graph)["graph"]!.GetValue<string>());
        Assert.Equal("dot", graphFrame["format"]!.GetValue<string>());
    }
}
