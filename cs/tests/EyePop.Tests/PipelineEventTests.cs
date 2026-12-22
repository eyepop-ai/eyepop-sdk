using System.Collections.Concurrent;
using EyePop.Protocol;
using Xunit;
using static EyePop.Tests.Rig;

namespace EyePop.Tests;

public class PipelineEventTests
{
    private static readonly TimeSpan Soon = TimeSpan.FromSeconds(5);

    /// <summary>One handler per Event type, each logging the Event's name.</summary>
    private static Handler[] Logging(ConcurrentQueue<string> log) => [
        Handler.On<OpenedEvent>(_ => { log.Enqueue("opened"); return default; }),
        Handler.On<FailedEvent>(e => { log.Enqueue($"failed {e.Cause.Kind} {e.Cause.CloseCode}"); return default; }),
        Handler.On<ClosedEvent>(_ => { log.Enqueue("closed"); return default; })];

    /// <summary>Makes the Pipeline give up with no Run open. The ping only makes it read the socket.</summary>
    private static async Task GiveUp(Pipeline pipeline, FakeSocket socket)
    {
        var ping = pipeline.PingAsync();
        socket.Close(1009, "message_too_big");
        await Assert.ThrowsAsync<EyePopException>(() => ping.WaitAsync(Soon));
    }

    [Fact]
    public async Task Each_Event_handler_is_called_once_with_no_Run_open()
    {
        var rig = new Rig();
        var log = new ConcurrentQueue<string>();
        var (pipeline, socket) = await rig.Open(handlers: Logging(log));

        await GiveUp(pipeline, socket);
        await pipeline.CloseAsync().WaitAsync(Soon);

        Assert.Equal(["opened", "failed closed 1009", "closed"], log);
    }

    [Fact]
    public async Task Connect_returns_after_the_opened_handlers()
    {
        var rig = new Rig();
        var release = new TaskCompletionSource();
        var entered = new TaskCompletionSource();
        var opening = rig.Open(handlers: Handler.On<OpenedEvent>(async _ => { entered.SetResult(); await release.Task; }));
        await entered.Task.WaitAsync(Soon);

        Assert.False(opening.IsCompleted);

        release.SetResult();
        await opening.WaitAsync(Soon);
    }

    [Fact]
    public async Task An_opened_handler_that_throws_fails_Connect_with_its_exception_and_closes_the_Pipeline()
    {
        var rig = new Rig();
        var log = new ConcurrentQueue<string>();
        var thrown = new InvalidOperationException("the handler broke");

        var failure = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            rig.Open(handlers: [Handler.On<OpenedEvent>(_ => throw thrown), .. Logging(log)]).WaitAsync(Soon));

        Assert.Same(thrown, failure);
        Assert.True(rig.Sockets.Opened.Single().Disposed);
        Assert.Empty(log);
    }

    [Fact]
    public async Task Connect_cancelled_while_an_opened_handler_runs_closes_without_waiting_for_it()
    {
        var rig = new Rig();
        var log = new ConcurrentQueue<string>();
        var (entered, release) = (new TaskCompletionSource(), new TaskCompletionSource());
        using var cancel = new CancellationTokenSource();
        var connecting = Pipeline.ConnectAsync(EmptyPop, LocalConfig, rig.Deps(), cancel.Token,
            [Handler.On<OpenedEvent>(async _ => { entered.SetResult(); await release.Task; }), .. Logging(log)]);
        var socket = await rig.Sockets.Socket(0);
        await Answer(socket, "setPop");
        await entered.Task.WaitAsync(Soon);

        cancel.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => connecting.WaitAsync(Soon));
        Assert.True(socket.Disposed);
        release.SetResult();
        // That no later handler is called has no event to wait for.
        await Eventually.Settle();
        Assert.Empty(log);
    }

    [Fact]
    public async Task An_opened_handler_that_blocks_its_thread_does_not_hold_up_a_cancelled_Connect()
    {
        var rig = new Rig();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        using var cancel = new CancellationTokenSource();
        var connecting = Pipeline.ConnectAsync(EmptyPop, LocalConfig, rig.Deps(), cancel.Token,
            Handler.On<OpenedEvent>(_ => { entered.SetResult(); release.Wait(TimeSpan.FromSeconds(30)); return default; }));
        await Answer(await rig.Sockets.Socket(0), "setPop");
        await entered.Task.WaitAsync(Soon);

        cancel.Cancel();

        try
        {
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => connecting.WaitAsync(Soon));
        }
        finally
        {
            release.Set();
        }
    }

    [Fact]
    public async Task A_refused_Connect_fires_no_Event()
    {
        var rig = new Rig();
        var log = new ConcurrentQueue<string>();
        rig.Sockets.FailNext(404);

        await Assert.ThrowsAsync<EyePopException>(() => Pipeline.ConnectAsync(EmptyPop, LocalConfig, rig.Deps(), default, Logging(log)).WaitAsync(Soon));

        // That no handler is called has no event to wait for.
        await Eventually.Settle();
        Assert.Empty(log);
    }

    [Fact]
    public async Task A_cancelled_Connect_fires_no_Event()
    {
        var rig = new Rig();
        var log = new ConcurrentQueue<string>();
        using var cancel = new CancellationTokenSource();
        var connecting = Pipeline.ConnectAsync(EmptyPop, LocalConfig, rig.Deps(), cancel.Token, Logging(log));
        await (await rig.Sockets.Socket(0)).SentOfType("setPop");

        cancel.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => connecting.WaitAsync(Soon));
        // That no handler is called has no event to wait for.
        await Eventually.Settle();
        Assert.Empty(log);
    }

    [Fact]
    public async Task Every_give_up_fires_its_own_failed_Event()
    {
        var rig = new Rig();
        var log = new ConcurrentQueue<string>();
        var (pipeline, first) = await rig.Open(handlers: Logging(log));
        await GiveUp(pipeline, first);
        var setPop = pipeline.SetPopAsync(EmptyPop);
        var second = await rig.Sockets.Socket(1);
        // The pop the Pipeline still holds goes first, then the one the caller set.
        await Answer(second, "setPop", 0);
        await Answer(second, "setPop", 1);
        await setPop.WaitAsync(Soon);

        await GiveUp(pipeline, second);
        await pipeline.CloseAsync().WaitAsync(Soon);

        Assert.Equal(["opened", "failed closed 1009", "failed closed 1009", "closed"], log);
    }

    [Fact]
    public async Task A_socket_the_server_closes_for_being_idle_is_no_failure()
    {
        var rig = new Rig();
        var log = new ConcurrentQueue<string>();
        var (pipeline, socket) = await rig.Open(handlers: Logging(log));
        var run = pipeline.Run(Url);
        var messages = run.Messages().GetAsyncEnumerator();
        var next = messages.MoveNextAsync().AsTask();
        socket.Say(new { type = "end", id = run.Id, reason = "eos" });
        socket.Close(1000, "idle");
        Assert.True(await next.WaitAsync(Soon));
        await Eventually.True(() => pipeline.Status().State == PipelineState.Idle);
        await messages.DisposeAsync();
        await pipeline.CloseAsync().WaitAsync(Soon);

        Assert.Equal(["opened", "closed"], log);
    }

    [Fact]
    public async Task Closed_fires_once_however_often_and_concurrently_the_Pipeline_is_closed()
    {
        var rig = new Rig();
        var log = new ConcurrentQueue<string>();
        var (pipeline, _) = await rig.Open(handlers: Logging(log));

        await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(() => pipeline.CloseAsync()))).WaitAsync(Soon);
        await pipeline.CloseAsync();
        await pipeline.DisposeAsync();

        Assert.Equal(["opened", "closed"], log);
    }

    [Fact]
    public async Task Closed_fires_after_the_socket_is_closed()
    {
        var rig = new Rig();
        var disposed = false;
        var (pipeline, socket) = await rig.Open(handlers: Handler.On<ClosedEvent>(_ => { disposed = rig.Sockets.Opened.Single().Disposed; return default; }));

        await pipeline.CloseAsync().WaitAsync(Soon);

        Assert.True(disposed);
    }

    [Fact]
    public async Task Close_waits_for_a_running_handler()
    {
        var rig = new Rig();
        var (entered, release) = (new TaskCompletionSource(), new TaskCompletionSource());
        var (pipeline, socket) = await rig.Open(handlers: Handler.On<FailedEvent>(async _ => { entered.SetResult(); await release.Task; }));
        await GiveUp(pipeline, socket);
        await entered.Task.WaitAsync(Soon);

        var closing = pipeline.CloseAsync();

        await Eventually.True(() => pipeline.BackgroundTasks == 0);
        await Eventually.Settle();
        Assert.False(closing.IsCompleted);
        release.SetResult();
        await closing.WaitAsync(Soon);
    }

    [Fact]
    public async Task A_failed_handler_can_close_the_Pipeline_and_wait_for_it()
    {
        var rig = new Rig();
        Pipeline pipeline = null!;
        var closed = new TaskCompletionSource();
        (pipeline, var socket) = await rig.Open(handlers: Handler.On<FailedEvent>(async _ => { await pipeline.CloseAsync(); closed.SetResult(); }));

        await GiveUp(pipeline, socket);

        await closed.Task.WaitAsync(Soon);
        await pipeline.CloseAsync().WaitAsync(Soon);
        Assert.Equal(PipelineState.Closed, pipeline.Status().State);
    }

    [Fact]
    public async Task A_closed_handler_can_dispose_the_Pipeline()
    {
        var rig = new Rig();
        Pipeline pipeline = null!;
        (pipeline, _) = await rig.Open(handlers: Handler.On<ClosedEvent>(async _ => await pipeline.DisposeAsync()));

        await pipeline.CloseAsync().WaitAsync(Soon);
    }

    [Fact]
    public async Task Work_a_handler_left_behind_waits_for_the_handlers_like_any_other_caller()
    {
        var rig = new Rig();
        Pipeline pipeline = null!;
        var (failedReturned, closedEntered, release) = (new TaskCompletionSource(), new TaskCompletionSource(), new TaskCompletionSource());
        Task left = null!;
        (pipeline, var socket) = await rig.Open(handlers: [
            Handler.On<FailedEvent>(_ => { left = Task.Run(async () => { await failedReturned.Task; await pipeline.CloseAsync(); }); return default; }),
            Handler.On<ClosedEvent>(async _ => { closedEntered.SetResult(); await release.Task; })]);
        await GiveUp(pipeline, socket);
        await Eventually.True(() => left is not null);
        await Eventually.Settle();

        failedReturned.SetResult();
        await closedEntered.Task.WaitAsync(Soon);
        await Eventually.Settle();

        Assert.False(left.IsCompleted);
        release.SetResult();
        await left.WaitAsync(Soon);
    }

    [Fact]
    public async Task A_failed_handler_can_set_the_pop_and_wait_for_the_answer()
    {
        var rig = new Rig();
        Pipeline pipeline = null!;
        var recovered = new TaskCompletionSource();
        (pipeline, var socket) = await rig.Open(handlers: Handler.On<FailedEvent>(async _ => { await pipeline.SetPopAsync(EmptyPop); recovered.SetResult(); }));

        await GiveUp(pipeline, socket);
        var second = await rig.Sockets.Socket(1);
        await Answer(second, "setPop", 0);
        await Answer(second, "setPop", 1);

        await recovered.Task.WaitAsync(Soon);
        await pipeline.CloseAsync().WaitAsync(Soon);
    }

    [Fact]
    public async Task A_handler_that_throws_stops_neither_the_handlers_after_it_nor_the_close()
    {
        var rig = new Rig();
        var log = new ConcurrentQueue<string>();
        var (pipeline, socket) = await rig.Open(handlers: [
            Handler.On<FailedEvent>(_ => throw new InvalidOperationException()),
            Handler.On<ClosedEvent>(_ => throw new InvalidOperationException()),
            .. Logging(log)]);
        await GiveUp(pipeline, socket);

        await Assert.ThrowsAsync<InvalidOperationException>(() => pipeline.CloseAsync().WaitAsync(Soon));

        Assert.Equal(["opened", "failed closed 1009", "closed"], log);
        Assert.Equal(PipelineState.Closed, pipeline.Status().State);
    }

    [Fact]
    public async Task Every_close_throws_the_first_exception_a_handler_threw()
    {
        var rig = new Rig();
        var first = new InvalidOperationException("first");
        var (pipeline, socket) = await rig.Open(handlers: [
            Handler.On<FailedEvent>(_ => throw first),
            Handler.On<FailedEvent>(_ => throw new InvalidOperationException("second")),
            Handler.On<ClosedEvent>(_ => throw new InvalidOperationException("third"))]);
        await GiveUp(pipeline, socket);

        Assert.Same(first, await Assert.ThrowsAsync<InvalidOperationException>(() => pipeline.CloseAsync().WaitAsync(Soon)));
        Assert.Same(first, await Assert.ThrowsAsync<InvalidOperationException>(async () => await pipeline.DisposeAsync()));
    }
}
