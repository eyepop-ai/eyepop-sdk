using System.Collections.Concurrent;
using System.Reflection;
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

    // The Run shows nobody when its Pipeline has got this far, and the races below need to start after it.
    private static T Field<T>(object owner, string name) =>
        (T)owner.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(owner)!;

    private static object PipelineOf(Run run) => Field<object>(Field<object>(run, "_feed"), "_pipeline");

    /// <summary>Waits for a task to end, however it ends.</summary>
    private static Task Ended(Task task) => Task.WhenAny(task).WaitAsync(Soon);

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
        var run = rig.RunOnce(UrlSource);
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
        var run = rig.RunOnce(UrlSource);
        var id = run.Id;

        var socket = await Connected(rig);

        Assert.Equal(id, Id(await socket.SentOfType("setSource")));
        Assert.NotEqual(id, Id(await socket.SentOfType("setPop")));
        await run.DisposeAsync();
    }

    [Fact]
    public async Task A_wrong_configuration_reaches_the_reader_and_not_the_caller()
    {
        var run = Pipeline.RunOnce(EmptyPop, UrlSource, new Config(PipelineUrl: "not a url"));

        var error = await Assert.ThrowsAsync<EyePopException>(() => run.DrainAsync().WaitAsync(Soon));

        Assert.Equal(ErrorKind.InvalidConfig, error.Kind);
    }

    [Fact]
    public async Task A_failure_to_connect_reaches_the_reader()
    {
        var rig = new Rig();
        rig.Sockets.FailNext(404);
        var run = rig.RunOnce(UrlSource);

        var error = await Assert.ThrowsAsync<EyePopException>(() => run.DrainAsync().WaitAsync(Soon));

        Assert.Equal((ErrorKind.UpgradeRefused, 404), (error.Kind, error.Status));
    }

    [Fact]
    public async Task What_an_opened_handler_throws_reaches_the_reader_and_not_Dispose_too()
    {
        var rig = new Rig();
        // Its token equals that of a reader without one, which nobody can cancel.
        var thrown = new OperationCanceledException("the handler gave up");
        var run = rig.RunOnce(UrlSource, Handler.On<OpenedEvent>(_ => throw thrown));
        var draining = run.DrainAsync();
        var socket = await rig.Sockets.Socket(0);
        await Answer(socket, "setPop");

        Assert.Same(thrown, await Assert.ThrowsAsync<OperationCanceledException>(() => draining.WaitAsync(Soon)));
        AssertClosed(socket);
        await run.DisposeAsync().AsTask().WaitAsync(Soon);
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
        var draining = rig.RunOnce(UrlSource).DrainAsync(cancel.Token);
        var socket = await rig.Sockets.Socket(0);

        cancel.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => draining.WaitAsync(Soon));
        Assert.True(socket.Disposed);
    }

    [Fact]
    public async Task Cancel_closes_the_Pipeline_when_nobody_reads_the_Run()
    {
        var rig = new Rig();
        var run = rig.RunOnce(UrlSource);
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
        var run = rig.RunOnce(UrlSource, Handler.On<EndMessage>(m => { ends.Enqueue(m.Reason); }));
        await Connected(rig);

        run.Cancel();

        Assert.Equal([new EndMessage(run.Id, EndMessageReason.Stopped)], await All(run).WaitAsync(Soon));
        Assert.Equal([EndMessageReason.Stopped], ends);
    }

    [Fact]
    public async Task A_Run_cancelled_while_connecting_ends_stopped_without_an_error()
    {
        var rig = new Rig();
        var run = rig.RunOnce(UrlSource);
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
        var run = rig.RunOnce(UrlSource);
        var socket = await Connected(rig);

        await run.DisposeAsync().AsTask().WaitAsync(Soon);

        AssertClosed(socket);
    }

    [Fact]
    public async Task A_failure_while_closing_reaches_the_reader()
    {
        var rig = new Rig();
        var thrown = new InvalidOperationException("the handler broke");
        var run = rig.RunOnce(UrlSource, Handler.On<ClosedEvent>(_ => throw thrown));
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
        var run = rig.RunOnce(UrlSource, Handler.On<ClosedEvent>(_ => throw new InvalidOperationException()));
        await Connected(rig);

        await Assert.ThrowsAsync<InvalidOperationException>(() => run.DisposeAsync().AsTask().WaitAsync(Soon));
    }

    [Theory]
    [InlineData("the source ends with an error")]
    [InlineData("the Run fails")]
    public async Task A_failure_while_closing_does_not_hide_what_ended_the_Run(string ending)
    {
        var rig = new Rig();
        Handler[] handlers = [
            Handler.On<FailedEvent>(_ => throw new InvalidOperationException()),
            Handler.On<ClosedEvent>(_ => throw new InvalidOperationException())];
        var run = rig.RunOnce(UrlSource, ending == "the Run fails" ? handlers : handlers[1..]);
        var draining = run.DrainAsync();
        var socket = await Connected(rig);

        if (ending == "the Run fails") socket.Close(1009, "message_too_big");
        else socket.Say(new { type = "end", id = run.Id, reason = "error" });

        var error = await Assert.ThrowsAsync<EyePopException>(() => draining.WaitAsync(Soon));
        if (ending == "the Run fails") Assert.Equal(1009, error.CloseCode);
        else Assert.Equal("end_error", error.ErrorCode);
    }

    [Fact]
    public async Task An_opened_handler_can_dispose_the_Run()
    {
        var rig = new Rig();
        Run run = null!;
        var ready = new TaskCompletionSource();
        run = rig.RunOnce(UrlSource, Handler.On<OpenedEvent>(async _ => { await ready.Task; await run.DisposeAsync(); }));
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
        run = rig.RunOnce(UrlSource, Handler.On<OpenedEvent>(async _ => { await ready.Task; refused.SetResult(await Record.ExceptionAsync(() => run.DrainAsync())); }));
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

    [Fact]
    public async Task A_closed_handlers_exception_reaches_Dispose_when_the_reader_was_cancelled()
    {
        var rig = new Rig();
        var thrown = new InvalidOperationException("the handler broke");
        using var cancel = new CancellationTokenSource();
        var run = rig.RunOnce(UrlSource, Handler.On<ClosedEvent>(_ => throw thrown));
        var draining = run.DrainAsync(cancel.Token);
        await Connected(rig);

        cancel.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => draining.WaitAsync(Soon));
        Assert.Same(thrown, await Assert.ThrowsAsync<InvalidOperationException>(() => run.DisposeAsync().AsTask().WaitAsync(Soon)));
        await run.DisposeAsync();
    }

    [Fact]
    public async Task A_closed_handlers_exception_a_stopped_loop_threw_is_not_thrown_by_Dispose_too()
    {
        var rig = new Rig();
        var thrown = new InvalidOperationException("the handler broke");
        var run = rig.RunOnce(UrlSource, Handler.On<ClosedEvent>(_ => throw thrown));
        var reading = Task.Run(async () => { await foreach (var _ in run) break; });
        var socket = await Connected(rig);
        socket.Say(Prediction(run.Id, 1));

        Assert.Same(thrown, await Assert.ThrowsAsync<InvalidOperationException>(() => reading.WaitAsync(Soon)));
        await run.DisposeAsync();
    }

    [Fact]
    public async Task Dispose_is_quiet_when_the_reader_got_an_earlier_failure()
    {
        var rig = new Rig();
        var run = rig.RunOnce(UrlSource, Handler.On<ClosedEvent>(_ => throw new InvalidOperationException()));
        var draining = run.DrainAsync();
        (await Connected(rig)).Close(1009, "message_too_big");
        await Assert.ThrowsAsync<EyePopException>(() => draining.WaitAsync(Soon));

        await run.DisposeAsync().AsTask().WaitAsync(Soon);
    }

    [Fact]
    public async Task What_an_opened_handler_throws_reaches_Dispose_when_nobody_read_the_Run()
    {
        var rig = new Rig();
        // A cancellation nobody asked for, carrying no token, is a failure like any other.
        var thrown = new OperationCanceledException("the handler gave up");
        var run = rig.RunOnce(UrlSource, Handler.On<OpenedEvent>(_ => throw thrown));
        var socket = await rig.Sockets.Socket(0);
        await Answer(socket, "setPop");
        await Eventually.True(() => socket.Disposed);

        Assert.Same(thrown, await Assert.ThrowsAsync<OperationCanceledException>(() => run.DisposeAsync().AsTask().WaitAsync(Soon)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_reader_cancelled_while_an_opened_handler_hangs_does_not_wait_for_it(bool messages)
    {
        var rig = new Rig();
        var log = new ConcurrentQueue<string>();
        var (entered, release) = (new TaskCompletionSource(), new TaskCompletionSource());
        using var cancel = new CancellationTokenSource();
        var run = rig.RunOnce(UrlSource,
            Handler.On<OpenedEvent>(async _ => { entered.SetResult(); await release.Task; }),
            Handler.On<ClosedEvent>(_ => { log.Enqueue("closed"); }));
        var reading = messages
            ? Task.Run(async () => { await foreach (var _ in run.Messages().WithCancellation(cancel.Token)) { } })
            : run.DrainAsync(cancel.Token);
        var socket = await rig.Sockets.Socket(0);
        await Answer(socket, "setPop");
        await entered.Task.WaitAsync(Soon);

        cancel.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => reading.WaitAsync(Soon));
        await run.DisposeAsync().AsTask().WaitAsync(Soon);
        Assert.True(socket.Disposed);
        release.SetResult();
        Assert.Empty(log);
    }

    [Fact]
    public async Task An_opened_handler_cancelled_with_the_readers_token_is_not_thrown_by_Dispose()
    {
        var rig = new Rig();
        var entered = new TaskCompletionSource();
        using var cancel = new CancellationTokenSource();
        var run = rig.RunOnce(UrlSource,
            Handler.On<OpenedEvent>(async _ => { entered.SetResult(); await Task.Delay(Timeout.Infinite, cancel.Token); }));
        var draining = run.DrainAsync(cancel.Token);
        await Answer(await rig.Sockets.Socket(0), "setPop");
        await entered.Task.WaitAsync(Soon);

        cancel.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => draining.WaitAsync(Soon));
        await Ended(Field<Task>(Field<object>(PipelineOf(run), "_events"), "_opening"));
        await run.DisposeAsync().AsTask().WaitAsync(Soon);
    }

    [Fact]
    public async Task A_closed_handler_cancelled_with_the_readers_token_does_not_hide_what_the_next_one_throws()
    {
        var rig = new Rig();
        // Not the reader's cancellation, though it is one too.
        var thrown = new OperationCanceledException("the next handler gave up");
        var entered = new TaskCompletionSource();
        using var cancel = new CancellationTokenSource();
        var run = rig.RunOnce(UrlSource,
            Handler.On<ClosedEvent>(async _ => { entered.SetResult(); await Task.Delay(Timeout.Infinite, cancel.Token); }),
            Handler.On<ClosedEvent>(_ => throw thrown));
        var draining = run.DrainAsync(cancel.Token);
        var socket = await Connected(rig);
        socket.Say(new { type = "end", id = run.Id, reason = "eos" });
        await entered.Task.WaitAsync(Soon);

        cancel.Cancel();

        await draining.WaitAsync(Soon);
        Assert.Same(thrown, await Assert.ThrowsAsync<OperationCanceledException>(() => run.DisposeAsync().AsTask().WaitAsync(Soon)));
    }

    [Fact]
    public async Task A_handlers_own_cancellation_that_a_cancelled_reader_got_is_not_thrown_by_Dispose_too()
    {
        var rig = new Rig();
        var thrown = new OperationCanceledException("the handler gave up");
        var run = rig.RunOnce(UrlSource, Handler.On<OpenedEvent>(_ => throw thrown));
        await Answer(await rig.Sockets.Socket(0), "setPop");
        await Ended(Field<Task>(Field<object>(run, "_feed"), "_started"));
        using var cancel = new CancellationTokenSource();
        cancel.Cancel();

        Assert.Same(thrown, await Assert.ThrowsAsync<OperationCanceledException>(() => run.DrainAsync(cancel.Token).WaitAsync(Soon)));
        await run.DisposeAsync().AsTask().WaitAsync(Soon);
    }

    [Fact]
    public async Task A_message_handlers_own_cancellation_is_the_one_failure_when_a_closed_handler_throws_too()
    {
        var rig = new Rig();
        var thrown = new OperationCanceledException("the handler gave up");
        using var cancel = new CancellationTokenSource();
        var run = rig.RunOnce(UrlSource,
            Handler.On<PredictionMessage>(_ => { cancel.Cancel(); throw thrown; }),
            Handler.On<ClosedEvent>(_ => throw new InvalidOperationException()));
        var draining = run.DrainAsync(cancel.Token);
        var socket = await Connected(rig);
        socket.Say(Prediction(run.Id, 1));

        Assert.Same(thrown, await Assert.ThrowsAsync<OperationCanceledException>(() => draining.WaitAsync(Soon)));
        await run.DisposeAsync().AsTask().WaitAsync(Soon);
    }

    [Fact]
    public async Task A_loop_that_cancels_and_stops_leaves_the_handlers_exception_to_Dispose()
    {
        var rig = new Rig();
        var thrown = new InvalidOperationException("the handler broke");
        using var cancel = new CancellationTokenSource();
        var run = rig.RunOnce(UrlSource, Handler.On<ClosedEvent>(_ => throw thrown));
        var reading = Task.Run(async () =>
        {
            await foreach (var _ in run.WithCancellation(cancel.Token))
            {
                run.Cancel();
                // Only a Pipeline that has closed already lets a cancelled reader get as far as the handlers' exception.
                await Ended(Field<Task>(PipelineOf(run), "_closed"));
                cancel.Cancel();
                break;
            }
        });
        var socket = await Connected(rig);
        socket.Say(Prediction(run.Id, 1));

        await reading.WaitAsync(Soon);
        Assert.Same(thrown, await Assert.ThrowsAsync<InvalidOperationException>(() => run.DisposeAsync().AsTask().WaitAsync(Soon)));
    }

    [Fact]
    public async Task Cancelling_the_reader_frees_a_closed_handler_that_waits_for_it()
    {
        var rig = new Rig();
        var (entered, readerDone) = (new TaskCompletionSource(), new TaskCompletionSource());
        using var cancel = new CancellationTokenSource();
        var run = rig.RunOnce(UrlSource, Handler.On<ClosedEvent>(async _ => { entered.SetResult(); await readerDone.Task; }));
        var reading = Task.Run(async () => { try { await run.DrainAsync(cancel.Token); } finally { readerDone.SetResult(); } });
        var socket = await Connected(rig);
        socket.Say(new { type = "end", id = run.Id, reason = "eos" });
        await entered.Task.WaitAsync(Soon);

        cancel.Cancel();

        await reading.WaitAsync(Soon);
        await run.DisposeAsync().AsTask().WaitAsync(Soon);
    }

    [Fact]
    public async Task A_closed_handler_can_itself_read_a_Run_nobody_else_reads()
    {
        var rig = new Rig();
        Run run = null!;
        run = rig.RunOnce(UrlSource, Handler.On<ClosedEvent>(async _ => await run.DrainAsync()));
        await Connected(rig);

        await run.DisposeAsync().AsTask().WaitAsync(Soon);
    }

    [Fact]
    public async Task An_unexpected_failure_to_start_the_source_closes_the_Pipeline_of_an_unread_Run()
    {
        var rig = new Rig();
        var failing = false;
        var deps = rig.Deps() with { Random = () => failing ? throw Once() : 0.5 };
        Exception Once()
        {
            failing = false;
            return new InvalidOperationException("no source today");
        }
        var run = Pipeline.RunOnce(EmptyPop, UrlSource, [Handler.On<OpenedEvent>(_ => { failing = true; })], () => (LocalConfig, deps));
        var socket = await rig.Sockets.Socket(0);
        await Answer(socket, "setPop");

        await Eventually.True(() => socket.Disposed);

        Assert.DoesNotContain(socket.SentJson, j => Type(j) == "setSource");
        await run.DisposeAsync();
    }

    /// <summary>A Run whose reader was cancelled while its OpenedEvent handler still ran. The handler ends as <paramref name="release"/> does.</summary>
    private static async Task<Run> WithAHandlerLeftBehind(TaskCompletionSource release)
    {
        var rig = new Rig();
        var entered = new TaskCompletionSource();
        using var cancel = new CancellationTokenSource();
        var run = rig.RunOnce(UrlSource, Handler.On<OpenedEvent>(async _ => { entered.SetResult(); await release.Task; }));
        var draining = run.DrainAsync(cancel.Token);
        await Answer(await rig.Sockets.Socket(0), "setPop");
        await entered.Task.WaitAsync(Soon);
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => draining.WaitAsync(Soon));
        return run;
    }

    public static TheoryData<Exception> Thrown() => [new InvalidOperationException("late"), new OperationCanceledException("late")];

    [Theory]
    [MemberData(nameof(Thrown))]
    public async Task What_a_handler_left_behind_threw_before_Dispose_reaches_it(Exception thrown)
    {
        var release = new TaskCompletionSource();
        var run = await WithAHandlerLeftBehind(release);
        release.SetException(thrown);
        // That the handler has ended has no event to wait for.
        await Eventually.Settle();

        Assert.Same(thrown, await Record.ExceptionAsync(() => run.DisposeAsync().AsTask().WaitAsync(Soon)));
    }

    [Fact]
    public async Task What_a_handler_left_behind_throws_after_Dispose_is_discarded()
    {
        var release = new TaskCompletionSource();
        var run = await WithAHandlerLeftBehind(release);
        await run.DisposeAsync().AsTask().WaitAsync(Soon);

        release.SetException(new InvalidOperationException("late"));
        await Eventually.Settle();

        await run.DisposeAsync().AsTask().WaitAsync(Soon);
    }

    [Fact]
    public async Task What_a_handler_left_behind_throws_is_never_an_unobserved_task_exception()
    {
        var thrown = new InvalidOperationException("late, and seen by nobody");
        var unobserved = new ConcurrentQueue<Exception>();
        EventHandler<UnobservedTaskExceptionEventArgs> watch = (_, e) => unobserved.Enqueue(e.Exception);
        TaskScheduler.UnobservedTaskException += watch;
        try
        {
            await LeaveOneBehind(thrown);
            for (var i = 0; i < 3; i++)
            {
                await Eventually.Settle();
                GC.Collect();
                GC.WaitForPendingFinalizers();
            }
        }
        finally
        {
            TaskScheduler.UnobservedTaskException -= watch;
        }

        Assert.DoesNotContain(unobserved, e => e.ToString().Contains(thrown.Message));

        static async Task LeaveOneBehind(Exception thrown)
        {
            var release = new TaskCompletionSource();
            var run = await WithAHandlerLeftBehind(release);
            await run.DisposeAsync();
            release.SetException(thrown);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_loop_that_cancels_its_token_and_breaks_exits_quietly(bool handlerThrows)
    {
        var rig = new Rig();
        var thrown = new InvalidOperationException("the handler broke");
        using var cancel = new CancellationTokenSource();
        var run = rig.RunOnce(UrlSource, Handler.On<ClosedEvent>(_ => { if (handlerThrows) throw thrown; }));
        var reading = Task.Run(async () => { await foreach (var _ in run.WithCancellation(cancel.Token)) { cancel.Cancel(); break; } });
        var socket = await Connected(rig);
        socket.Say(Prediction(run.Id, 1));

        await reading.WaitAsync(Soon);

        Assert.Same(handlerThrows ? thrown : null, await Record.ExceptionAsync(() => run.DisposeAsync().AsTask().WaitAsync(Soon)));
        AssertClosed(socket);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_token_that_fires_while_the_Pipeline_closes_does_not_fail_a_Run_read_to_its_end(bool handlerThrows)
    {
        var rig = new Rig();
        var thrown = new InvalidOperationException("the handler broke");
        var (entered, release) = (new TaskCompletionSource(), new TaskCompletionSource());
        using var cancel = new CancellationTokenSource();
        var run = rig.RunOnce(UrlSource, Handler.On<ClosedEvent>(async _ => { entered.SetResult(); await release.Task; if (handlerThrows) throw thrown; }));
        var draining = run.DrainAsync(cancel.Token);
        var socket = await Connected(rig);
        socket.Say(new { type = "end", id = run.Id, reason = "eos" });
        await entered.Task.WaitAsync(Soon);

        cancel.Cancel();

        await draining.WaitAsync(Soon);
        release.SetResult();
        Assert.Same(handlerThrows ? thrown : null, await Record.ExceptionAsync(() => run.DisposeAsync().AsTask().WaitAsync(Soon)));
    }

    [Fact]
    public async Task A_Run_its_opened_handler_cancelled_before_it_threw_has_no_stopped_end()
    {
        var rig = new Rig();
        Run run = null!;
        var ready = new TaskCompletionSource();
        var thrown = new EyePopException(ErrorKind.Closed, "mine");
        run = rig.RunOnce(UrlSource, Handler.On<OpenedEvent>(async _ => { await ready.Task; run.Cancel(); throw thrown; }));
        ready.SetResult();
        await Answer(await rig.Sockets.Socket(0), "setPop");
        var seen = new List<RunMessage>();

        var failure = await Record.ExceptionAsync(() => Task.Run(async () => { await foreach (var message in run.Messages()) seen.Add(message); }).WaitAsync(Soon));

        Assert.Same(thrown, failure);
        Assert.Empty(seen);
    }
}
