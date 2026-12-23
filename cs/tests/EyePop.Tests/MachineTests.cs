using System.Text.Json.Nodes;
using EyePop.Core;
using EyePop.Protocol;
using Xunit;
using static EyePop.Tests.Frames;

namespace EyePop.Tests;

public class MachineTests
{
    [Fact]
    public void Every_generated_run_message_has_a_source_id_the_core_can_read()
    {
        var variants = typeof(RunMessage).Assembly.GetTypes()
            .Where(t => !t.IsAbstract && t.IsSubclassOf(typeof(RunMessage)) && typeof(IMessage).IsAssignableFrom(t))
            .ToList();

        Assert.NotEmpty(variants);
        foreach (var variant in variants)
        {
            var message = (RunMessage)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(variant);
            Assert.Null(Record.Exception(() => Machine.RunId(message)));
        }
    }

    [Fact]
    public void The_options_reach_the_wire_and_no_mode_is_ever_sent()
    {
        var session = Session.Opened();
        var parameters = new Dictionary<long, Params> { [7] = new() { ["prompt"] = "a dog" } };

        session.SetSource(new Source(new Asset("uuid-1"), parameters, new RoiRectangle(0, 0, 1, 1), Fps: "5", Live: true));

        var sent = Assert.Single(session.Sent());
        Assert.Equal("uuid-1", sent["assetUuid"]!.GetValue<string>());
        Assert.Equal("5", sent["fps"]!.GetValue<string>());
        Assert.True(sent["live"]!.GetValue<bool>());
        Assert.Equal("rectangle", sent["roi"]!["type"]!.GetValue<string>());
        Assert.Equal("""[{"componentId":7,"values":{"prompt":"a dog"}}]""", sent["params"]!.ToJsonString());
        Assert.Null(sent["mode"]);
    }

    [Fact]
    public void A_setPop_changes_the_pop_only_when_the_server_answers_result()
    {
        var session = Session.Opened();
        var pop = new Protocol.Pop([new Protocol.RawComponent("source")]);

        session.Feed(new Input.SetPop(pop));
        var id = session.Issued();
        var before = session.State.Pop;
        session.Heard(new Result(id));

        Assert.NotSame(pop, before);
        Assert.Same(pop, session.State.Pop);
        Assert.Equal(id, Assert.Single(session.Of<Output.Completed>()).CommandId);
    }

    [Fact]
    public void An_error_with_no_id_becomes_the_last_error_and_reaches_no_run_or_command()
    {
        var session = Session.Opened();
        session.SetSource(Session.UrlSource());

        session.Heard(new ErrorMessage("internal", "a group is never live"));

        Assert.Empty(session.Out);
        Assert.Equal(ErrorKind.CommandRejected, session.State.Diagnostics.LastError!.Kind);
        Assert.Equal("internal", session.State.Diagnostics.LastError.ErrorCode);
        Assert.Contains("a group is never live", session.State.Diagnostics.LastError.Message);
    }

    [Fact]
    public void A_message_received_while_not_connected_is_from_the_old_socket_and_is_dropped()
    {
        var session = Session.Opened();
        var id = session.SetSource(Session.UrlSource());
        session.Fail(new Failure.SocketClosed(1001, null));

        session.Heard(new DroppedMessage(id, 1));

        Assert.Empty(session.Out);
    }

    [Fact]
    public void The_result_of_the_setPop_a_reconnect_sent_completes_no_command_and_keeps_the_pop()
    {
        var session = Session.Opened();
        var pop = session.State.Pop;
        session.Fail(new Failure.SocketClosed(1001, null));
        session.Open();
        var replay = session.Sent().Single()["id"]!.GetValue<string>();

        session.Heard(new Result(replay));

        Assert.Empty(session.Out);
        Assert.Same(pop, session.State.Pop);
        Assert.DoesNotContain(session.State.Pending, p => p.Id == replay);
    }

    [Fact]
    public void A_second_reconnect_sends_one_setPop_not_the_stale_one_from_the_first()
    {
        var session = Session.Opened();
        session.Fail(new Failure.SocketClosed(1001, null));
        session.Open();
        session.Fail(new Failure.SocketClosed(1001, null));

        session.Open();

        Assert.Single(session.Sent());
    }
}
