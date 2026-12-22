using System.Text.Json.Nodes;
using EyePop.Core;
using EyePop.Protocol;
using Xunit;

namespace EyePop.Tests;

public class HandlerTests
{
    [Fact]
    public void A_handler_can_be_registered_for_every_Message_and_Event_type()
    {
        var types = typeof(Sdk).Assembly.GetExportedTypes()
            .Where(type => type.IsSubclassOf(typeof(RunMessage)) || type.Namespace == "EyePop.Protocol" && type.Name.EndsWith("Event") && type != typeof(TrackEvent));

        Assert.Equal(types.Select(t => t.Name).Order(), NoticeTypes.Names.Keys.Select(t => t.Name).Order());
    }

    [Fact]
    public void Each_type_has_the_name_the_fixtures_give_it()
    {
        var names = JsonNode.Parse(BehaviorFixtures.Raw("behavior.schema.json"))!["$defs"]!["noticeType"]!["enum"]!.AsArray().Select(name => name!.GetValue<string>());

        Assert.Equal(names.Order(), NoticeTypes.Names.Values.Order());
        Assert.All(NoticeTypes.Names, entry => Assert.StartsWith(entry.Value, entry.Key.Name, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void A_type_that_is_neither_a_Message_nor_an_Event_is_refused_at_once()
    {
        Assert.Contains("Prediction ", Assert.Throws<ArgumentException>(() => Handler.On<Prediction>(_ => default)).Message);
        Assert.Throws<ArgumentException>(() => Handler.On<string>(_ => default));
    }

    [Fact]
    public void A_base_type_is_refused_at_once()
    {
        Assert.Throws<ArgumentException>(() => Handler.On<RunMessage>(_ => default));
        Assert.Throws<ArgumentException>(() => Handler.On<object>(_ => default));
    }

    [Fact]
    public async Task A_null_handler_fails_Connect()
    {
        var rig = new Rig();

        await Assert.ThrowsAsync<ArgumentException>(() => Pipeline.ConnectAsync(Rig.EmptyPop, Rig.LocalConfig, rig.Deps(), default, null!, null!));

        Assert.Equal(0, rig.Sockets.Attempts);
    }
}
