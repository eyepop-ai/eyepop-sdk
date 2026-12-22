using System.Collections.Concurrent;
using EyePop.Protocol;
using Xunit;
using static EyePop.Tests.Rig;
using static EyePop.Tests.Frames;

namespace EyePop.Tests;

public class RunOnceTests
{
    private static readonly TimeSpan Soon = TimeSpan.FromSeconds(5);

    /// <summary>Answers the pop of the pass and waits for its source.</summary>
    private static async Task<FakeSocket> Connected(Rig rig)
    {
        var socket = await rig.Sockets.Socket(0);
        await Answer(socket, "setPop");
        await socket.SentOfType("setSource");
        return socket;
    }

    private static void AssertClosed(FakeSocket socket)
    {
        Assert.Equal("quit", Type(socket.SentJson.Last()));
        Assert.True(socket.Disposed);
    }

    private static async Task<List<RunMessage>> All(Run run)
    {
        var messages = new List<RunMessage>();
        await foreach (var message in run.Messages()) messages.Add(message);
        return messages;
    }

    [Fact]
    public async Task A_pass_yields_the_predictions_of_its_source_and_then_closes_the_Pipeline()
    {
        var rig = new Rig();
        var run = rig.RunOnce(Url);
        var reading = Task.Run(async () => { var seen = new List<long?>(); await foreach (var p in run) seen.Add(p.Timestamp); return seen; });
        var socket = await Connected(rig);
        socket.Say(Prediction(run.Id, 1));
        socket.Say(Prediction(run.Id, 2));
        socket.Say(new { type = "end", id = run.Id, reason = "eos" });

        Assert.Equal([1L, 2L], await reading.WaitAsync(Soon));
        AssertClosed(socket);
    }

    [Fact]
    public async Task The_Run_has_the_id_of_its_source_before_the_Pipeline_has_connected()
    {
        var rig = new Rig();
        var run = rig.RunOnce(Url);
        var id = run.Id;

        var socket = await Connected(rig);

        Assert.Equal(id, Id(await socket.SentOfType("setSource")));
        Assert.NotEqual(id, Id(await socket.SentOfType("setPop")));
        await run.DisposeAsync();
    }

    [Fact]
    public async Task A_wrong_configuration_reaches_the_reader_and_not_the_caller()
    {
        var run = Pipeline.RunOnce(EmptyPop, Url, new Config(PipelineUrl: "not a url"), []);

        var error = await Assert.ThrowsAsync<EyePopException>(() => run.DrainAsync().WaitAsync(Soon));

        Assert.Equal(ErrorKind.InvalidConfig, error.Kind);
    }

    [Fact]
    public async Task A_failure_to_connect_reaches_the_reader()
    {
        var rig = new Rig();
        rig.Sockets.FailNext(404);
        var run = rig.RunOnce(Url);

        var error = await Assert.ThrowsAsync<EyePopException>(() => run.DrainAsync().WaitAsync(Soon));

        Assert.Equal((ErrorKind.UpgradeRefused, 404), (error.Kind, error.Status));
    }

    [Fact]
    public async Task What_an_opened_handler_throws_reaches_the_reader()
    {
        var rig = new Rig();
        var thrown = new InvalidOperationException("the handler broke");
        var run = rig.RunOnce(Url, Handler.On<OpenedEvent>(_ => throw thrown));
        var draining = run.DrainAsync();
        var socket = await rig.Sockets.Socket(0);
        await Answer(socket, "setPop");

        Assert.Same(thrown, await Assert.ThrowsAsync<InvalidOperationException>(() => draining.WaitAsync(Soon)));
        AssertClosed(socket);
    }

    [Fact]
    public async Task A_reader_that_stops_early_closes_the_Pipeline()
    {
        var rig = new Rig();
        var run = rig.RunOnce(LiveUrl);
        var reading = PipelineTestReading.TimestampsOf(run, 1);
        var socket = await Connected(rig);
        socket.Say(Prediction(run.Id, 1));

        await reading.WaitAsync(Soon);

        AssertClosed(socket);
    }

    [Fact]
    public async Task A_reader_cancelled_while_connecting_closes_the_Pipeline()
    {
        var rig = new Rig();
        using var cancel = new CancellationTokenSource();
        var draining = rig.RunOnce(Url).DrainAsync(cancel.Token);
        var socket = await rig.Sockets.Socket(0);

        cancel.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => draining.WaitAsync(Soon));
        Assert.True(socket.Disposed);
    }

    [Fact]
    public async Task Cancel_closes_the_Pipeline_when_nobody_reads_the_Run()
    {
        var rig = new Rig();
        var run = rig.RunOnce(Url);
        var socket = await Connected(rig);

        run.Cancel();

        await Eventually.True(() => socket.Disposed);
        AssertClosed(socket);
    }

    [Fact]
    public async Task A_Run_cancelled_after_its_source_was_sent_ends_stopped_and_tells_its_handlers()
    {
        var rig = new Rig();
        var ends = new ConcurrentQueue<EndMessageReason>();
        var run = rig.RunOnce(Url, Handler.On<EndMessage>(m => { ends.Enqueue(m.Reason); return default; }));
        await Connected(rig);

        run.Cancel();

        Assert.Equal([new EndMessage(run.Id, EndMessageReason.Stopped)], await All(run).WaitAsync(Soon));
        Assert.Equal([EndMessageReason.Stopped], ends);
    }

    [Fact]
    public async Task A_Run_cancelled_while_connecting_ends_stopped_without_an_error()
    {
        var rig = new Rig();
        var run = rig.RunOnce(Url);
        var socket = await rig.Sockets.Socket(0);

        run.Cancel();

        Assert.Equal([new EndMessage(run.Id, EndMessageReason.Stopped)], await All(run).WaitAsync(Soon));
        Assert.True(socket.Disposed);
        Assert.DoesNotContain(socket.SentJson, j => Type(j) == "setSource");
    }

    [Fact]
    public async Task Disposing_a_Run_nobody_read_closes_the_Pipeline_before_it_returns()
    {
        var rig = new Rig();
        var run = rig.RunOnce(Url);
        var socket = await Connected(rig);

        await run.DisposeAsync().AsTask().WaitAsync(Soon);

        AssertClosed(socket);
    }

    [Fact]
    public async Task A_failure_while_closing_reaches_the_reader()
    {
        var rig = new Rig();
        var thrown = new InvalidOperationException("the handler broke");
        var run = rig.RunOnce(Url, Handler.On<ClosedEvent>(_ => throw thrown));
        var draining = run.DrainAsync();
        var socket = await Connected(rig);
        socket.Say(new { type = "end", id = run.Id, reason = "eos" });

        Assert.Same(thrown, await Assert.ThrowsAsync<InvalidOperationException>(() => draining.WaitAsync(Soon)));
        await run.DisposeAsync();
    }

    [Fact]
    public async Task A_failure_while_closing_reaches_Dispose_when_nobody_read_the_Run()
    {
        var rig = new Rig();
        var run = rig.RunOnce(Url, Handler.On<ClosedEvent>(_ => throw new InvalidOperationException()));
        await Connected(rig);

        await Assert.ThrowsAsync<InvalidOperationException>(() => run.DisposeAsync().AsTask().WaitAsync(Soon));
    }

    [Fact]
    public async Task A_failure_while_closing_does_not_hide_the_error_the_source_ended_with()
    {
        var rig = new Rig();
        var run = rig.RunOnce(Url, Handler.On<ClosedEvent>(_ => throw new InvalidOperationException()));
        var draining = run.DrainAsync();
        var socket = await Connected(rig);
        socket.Say(new { type = "end", id = run.Id, reason = "error" });

        Assert.Equal("end_error", (await Assert.ThrowsAsync<EyePopException>(() => draining.WaitAsync(Soon))).Error);
    }

    [Fact]
    public async Task A_failure_while_closing_does_not_hide_the_one_that_ended_the_Run()
    {
        var rig = new Rig();
        var run = rig.RunOnce(Url,
            Handler.On<FailedEvent>(_ => throw new InvalidOperationException()),
            Handler.On<ClosedEvent>(_ => throw new InvalidOperationException()));
        var draining = run.DrainAsync();
        var socket = await Connected(rig);
        socket.Close(1009, "message_too_big");

        Assert.Equal(1009, (await Assert.ThrowsAsync<EyePopException>(() => draining.WaitAsync(Soon))).CloseCode);
    }

    [Fact]
    public async Task An_opened_handler_can_dispose_the_Run()
    {
        var rig = new Rig();
        Run run = null!;
        var ready = new TaskCompletionSource();
        run = rig.RunOnce(Url, Handler.On<OpenedEvent>(async _ => { await ready.Task; await run.DisposeAsync(); }));
        ready.SetResult();
        var socket = await rig.Sockets.Socket(0);
        await Answer(socket, "setPop");

        Assert.Equal([new EndMessage(run.Id, EndMessageReason.Stopped)], await All(run).WaitAsync(Soon));
    }

    [Fact]
    public async Task An_opened_handler_that_reads_the_Run_is_refused_and_not_left_waiting()
    {
        var rig = new Rig();
        Run run = null!;
        var ready = new TaskCompletionSource();
        var refused = new TaskCompletionSource<Exception?>();
        run = rig.RunOnce(Url, Handler.On<OpenedEvent>(async _ => { await ready.Task; refused.SetResult(await Record.ExceptionAsync(() => run.DrainAsync())); }));
        ready.SetResult();
        await Answer(await rig.Sockets.Socket(0), "setPop");

        Assert.IsType<InvalidOperationException>(await refused.Task.WaitAsync(Soon));
    }

    [Fact]
    public async Task A_live_source_that_never_connects_gives_up_like_Connect_does()
    {
        var rig = new Rig();
        var settings = new Core.Settings { GiveUpDuration = TimeSpan.FromSeconds(1) };
        for (var i = 0; i < 20; i++) rig.Sockets.FailNext(503);
        var draining = Pipeline.RunOnce(EmptyPop, LiveUrl, [], () => (LocalConfig, rig.Deps(settings: settings))).DrainAsync();

        while (!draining.IsCompleted)
        {
            rig.Time.Advance(TimeSpan.FromMilliseconds(500));
            await Task.Delay(2);
        }

        Assert.Equal(503, (await Assert.ThrowsAsync<EyePopException>(() => draining)).Status);
    }
}
