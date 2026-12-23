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
    public void A_base_type_or_one_that_is_neither_a_Message_nor_an_Event_is_refused_at_once()
    {
        Assert.Contains("Prediction ", Assert.Throws<ArgumentException>(() => Handler.On<Prediction>(_ => { })).Message);
        Assert.Throws<ArgumentException>(() => Handler.On<string>(_ => { }));
        Assert.Throws<ArgumentException>(() => Handler.On<RunMessage>(_ => { }));
        Assert.Throws<ArgumentException>(() => Handler.On<object>(_ => { }));
    }

    // Every way a user writes a handler. An async one bound to Action would return before its work is done.
    private static readonly Dictionary<string, Func<Task, Action, Handler>> Awaited = new()
    {
        ["async block lambda"] = (gate, done) => Handler.On<FailedEvent>(async _ => { await gate; done(); }),
        ["async expression lambda"] = (gate, done) => Handler.On<FailedEvent>(async _ => await gate.ContinueWith(_ => done())),
        ["lambda returning a Task"] = (gate, done) => Handler.On<FailedEvent>(_ => gate.ContinueWith(_ => done())),
        ["lambda returning a ValueTask"] = (gate, done) => Handler.On<FailedEvent>(_ => new ValueTask(gate.ContinueWith(_ => done()))),
        ["Task method group"] = (gate, done) => Handler.On<FailedEvent>(new Gated(gate, done).AsTask),
        ["ValueTask method group"] = (gate, done) => Handler.On<FailedEvent>(new Gated(gate, done).AsValueTask),
    };

    private static readonly Dictionary<string, Func<Action, Handler>> Plain = new()
    {
        ["block lambda"] = done => Handler.On<FailedEvent>(_ => { done(); }),
        ["expression lambda"] = done => Handler.On<FailedEvent>(_ => done()),
        ["void method group"] = done => Handler.On<FailedEvent>(new Gated(Task.CompletedTask, done).AsVoid),
        ["lambda returning a null Task"] = done => Handler.On<FailedEvent>(_ => { done(); return null!; }),
        ["lambda returning default"] = done => Handler.On<FailedEvent>(e => { done(); return default!; }),
    };

    private sealed class Gated(Task gate, Action done)
    {
        public async Task AsTask(FailedEvent e)
        {
            await gate;
            done();
        }

        public async ValueTask AsValueTask(FailedEvent e) => await AsTask(e);

        public void AsVoid(FailedEvent e) => done();
    }

    public static TheoryData<string> AwaitedNames() => new(Awaited.Keys);
    public static TheoryData<string> PlainNames() => new(Plain.Keys);

    private static readonly FailedEvent Notice = new(new Cause("closed"));

    [Theory]
    [MemberData(nameof(AwaitedNames))]
    public async Task A_handler_that_returns_a_task_is_awaited(string form)
    {
        var gate = new TaskCompletionSource();
        var done = false;

        var handling = Awaited[form](gate.Task, () => done = true).Handle(Notice).AsTask();

        Assert.False(handling.IsCompleted);
        gate.SetResult();
        await handling.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(done);
    }

    [Theory]
    [MemberData(nameof(PlainNames))]
    public async Task A_handler_with_nothing_to_wait_for_is_done_when_it_returns(string form)
    {
        var done = false;

        var handling = Plain[form](() => done = true).Handle(Notice);

        Assert.True(done);
        await handling;
    }

    [Fact]
    public async Task A_null_handler_fails_Connect()
    {
        var rig = new Rig();

        await Assert.ThrowsAsync<ArgumentException>(() => Pipeline.ConnectAsync(Rig.EmptyPop, Rig.LocalConfig, rig.Deps(), default, null!, null!));

        Assert.Equal(0, rig.Sockets.Attempts);
    }
}
