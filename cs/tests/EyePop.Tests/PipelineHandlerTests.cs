using System.Collections.Concurrent;
using EyePop.Protocol;
using Xunit;
using static EyePop.Tests.Rig;

namespace EyePop.Tests;

public class PipelineHandlerTests
{
    private static readonly TimeSpan Soon = TimeSpan.FromSeconds(5);

    [Fact]
    public async Task One_reconnect_with_three_open_Runs_read_by_three_readers_calls_a_handler_three_times()
    {
        var rig = new Rig();
        var calls = new ConcurrentQueue<ReconnectingMessage>();
        var (pipeline, socket) = await rig.Open(handlers: Handler.On<ReconnectingMessage>(m => { calls.Enqueue(m); return default; }));
        var readers = Enumerable.Range(0, 3).Select(_ => pipeline.Run(Url).Messages().GetAsyncEnumerator()).ToList();
        var next = readers.Select(r => r.MoveNextAsync().AsTask()).ToList();

        socket.Close(1001, "going away");
        await Task.WhenAll(next).WaitAsync(Soon);

        Assert.Equal(3, calls.Count);
        Assert.All(calls, m => Assert.Equal((1L, 1001L), (m.Attempt, m.Cause.CloseCode)));
    }

    [Fact]
    public async Task Handlers_of_a_type_are_awaited_in_registration_order_before_the_reader_gets_the_message()
    {
        var rig = new Rig();
        var log = new ConcurrentQueue<string>();
        Handler Logging(string name) => Handler.On<PredictionMessage>(async _ => { log.Enqueue($"{name} begins"); await Task.Yield(); log.Enqueue($"{name} ends"); });
        var (pipeline, socket) = await rig.Open(handlers: [Logging("b"), Logging("a")]);
        var run = pipeline.Run(Url);
        socket.Say(Prediction(run.Id, 1));

        await run.Messages().GetAsyncEnumerator().NextAsync();
        log.Enqueue("read");

        Assert.Equal(["b begins", "b ends", "a begins", "a ends", "read"], log);
    }

    [Fact]
    public async Task A_live_source_that_fails_calls_a_retrying_handler_and_iterating_its_predictions_skips_the_message()
    {
        var rig = new Rig();
        var calls = new ConcurrentQueue<RetryingMessage>();
        var (pipeline, socket) = await rig.Open(handlers: Handler.On<RetryingMessage>(m => { calls.Enqueue(m); return default; }));
        var run = pipeline.Run(LiveUrl);
        await using var predictions = run.GetAsyncEnumerator();
        var next = predictions.MoveNextAsync().AsTask();
        await socket.SentOfType("setSource");

        socket.Say(new { type = "end", id = run.Id, reason = "error", message = "wrong password" });
        await Eventually.True(() => !calls.IsEmpty);

        var retrying = Assert.Single(calls);
        Assert.Equal((RetryingMessageReason.Error, 1L, "wrong password"), (retrying.Reason, retrying.Attempt, retrying.Message));
        Assert.False(next.IsCompleted);
        Assert.Null(pipeline.Status().LastError);

        await pipeline.CloseAsync().WaitAsync(Soon);
        Assert.False(await next);
    }

    public static TheoryData<string> Ways() => ["predictions", "messages", "drain"];

    [Theory]
    [MemberData(nameof(Ways))]
    public async Task A_handler_is_called_whichever_way_the_Run_is_read(string way)
    {
        var rig = new Rig();
        var seen = new ConcurrentQueue<string>();
        var (pipeline, socket) = await rig.Open(handlers: [
            Handler.On<PredictionMessage>(m => { seen.Enqueue($"prediction {m.Prediction.Timestamp}"); return default; }),
            Handler.On<EndMessage>(m => { seen.Enqueue($"end {m.Reason}"); return default; })]);
        var run = pipeline.Run(Url);
        socket.Say(Prediction(run.Id, 1));
        socket.Say(Prediction(run.Id, 2));
        socket.Say(new { type = "end", id = run.Id, reason = "eos" });

        await (way switch
        {
            "predictions" => Task.Run(async () => { await foreach (var _ in run) { } }),
            "messages" => Task.Run(async () => { await foreach (var _ in run.Messages()) { } }),
            _ => run.DrainAsync(),
        }).WaitAsync(Soon);

        Assert.Equal(["prediction 1", "prediction 2", "end Eos"], seen);
    }

    [Fact]
    public async Task A_handler_that_throws_fails_the_read_with_its_own_exception()
    {
        var rig = new Rig();
        var thrown = new InvalidOperationException("the handler broke");
        var (pipeline, socket) = await rig.Open(handlers: Handler.On<PredictionMessage>(_ => throw thrown));
        var run = pipeline.Run(Url);
        socket.Say(Prediction(run.Id, 1));

        var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => run.DrainAsync().WaitAsync(Soon));

        Assert.Same(thrown, failure);
    }

    [Fact]
    public async Task A_handler_that_throws_stops_the_handlers_after_it()
    {
        var rig = new Rig();
        var called = false;
        var (pipeline, socket) = await rig.Open(handlers: [
            Handler.On<PredictionMessage>(_ => throw new InvalidOperationException()),
            Handler.On<PredictionMessage>(_ => { called = true; return default; })]);
        var run = pipeline.Run(Url);
        socket.Say(Prediction(run.Id, 1));

        await Assert.ThrowsAsync<InvalidOperationException>(() => run.DrainAsync().WaitAsync(Soon));

        Assert.False(called);
    }

    [Fact]
    public async Task A_handler_that_throws_cancels_the_source()
    {
        var rig = new Rig();
        var (pipeline, socket) = await rig.Open(handlers: Handler.On<PredictionMessage>(_ => throw new InvalidOperationException()));
        var run = pipeline.Run(Url);
        socket.Say(Prediction(run.Id, 1));

        await Assert.ThrowsAsync<InvalidOperationException>(() => run.DrainAsync().WaitAsync(Soon));

        Assert.Equal(run.Id, Id(await socket.SentOfType("stopSource")));
    }

    [Fact]
    public async Task A_slow_handler_holds_back_neither_the_Pipeline_nor_another_Run()
    {
        var rig = new Rig();
        var (entered, release) = (new TaskCompletionSource(), new TaskCompletionSource());
        var (pipeline, socket) = await rig.Open(handlers: Handler.On<StartMessage>(async _ => { entered.SetResult(); await release.Task; }));
        var slow = pipeline.Run(Url);
        var other = pipeline.Run(Url);
        socket.Say(new { type = "start", id = slow.Id });
        var draining = slow.DrainAsync();
        await entered.Task.WaitAsync(Soon);

        socket.Say(Prediction(other.Id, 7));

        Assert.Equal([7L], await PipelineTestReading.TimestampsOf(other, 1));
        Assert.Equal(PipelineState.Open, pipeline.Status().State);
        release.SetResult();
        await pipeline.CloseAsync().WaitAsync(Soon);
        await draining.WaitAsync(Soon);
    }

    [Fact]
    public async Task A_slow_handler_stops_the_socket_from_being_read_once_its_Runs_buffer_is_full()
    {
        var rig = new Rig();
        var (entered, release) = (new TaskCompletionSource(), new TaskCompletionSource());
        var (pipeline, socket) = await rig.Open(handlers: Handler.On<StartMessage>(async _ => { entered.SetResult(); await release.Task; }));
        var run = pipeline.Run(Url);
        var before = socket.Received;
        socket.Say(new { type = "start", id = run.Id });
        var draining = run.DrainAsync();
        await entered.Task.WaitAsync(Soon);

        for (var i = 0; i < 300; i++) socket.Say(Prediction(run.Id, i));

        await Eventually.True(() => socket.Received == before + 1 + 256);
        // That no further frame is read has no event to wait for.
        await Eventually.Settle();
        Assert.Equal(before + 1 + 256, socket.Received);
        release.SetResult();
        await Eventually.True(() => socket.Received == before + 1 + 300);
        await pipeline.CloseAsync().WaitAsync(Soon);
        await draining.WaitAsync(Soon);
    }

    [Fact]
    public async Task A_handler_can_send_a_command_and_wait_for_its_answer()
    {
        var rig = new Rig();
        Pipeline pipeline = null!;
        (pipeline, var socket) = await rig.Open(handlers: Handler.On<StartMessage>(async _ => await pipeline.PingAsync()));
        var run = pipeline.Run(Url);
        socket.Say(new { type = "start", id = run.Id });
        var next = run.Messages().GetAsyncEnumerator().NextAsync();

        socket.Say(new { type = "pong", id = Id(await socket.SentOfType("ping")) });

        Assert.IsType<StartMessage>(await next.WaitAsync(Soon));
    }

    [Fact]
    public async Task A_handler_can_cancel_its_Run()
    {
        var rig = new Rig();
        Run run = null!;
        var (pipeline, socket) = await rig.Open(handlers: Handler.On<StartMessage>(_ => { run.Cancel(); return default; }));
        run = pipeline.Run(Url);
        socket.Say(new { type = "start", id = run.Id });
        var draining = run.DrainAsync();

        await socket.SentOfType("stopSource");
        socket.Say(new { type = "end", id = run.Id, reason = "stopped" });

        await draining.WaitAsync(Soon);
    }

    [Fact]
    public async Task A_Message_handler_can_close_the_Pipeline_and_wait_for_it()
    {
        var rig = new Rig();
        Pipeline pipeline = null!;
        (pipeline, var socket) = await rig.Open(handlers: Handler.On<StartMessage>(async _ => await pipeline.CloseAsync()));
        var run = pipeline.Run(Url);
        socket.Say(new { type = "start", id = run.Id });

        await run.DrainAsync().WaitAsync(Soon);

        Assert.Equal(PipelineState.Closed, pipeline.Status().State);
    }

    [Fact]
    public async Task Drain_fails_when_the_source_ends_with_an_error()
    {
        var rig = new Rig();
        var (pipeline, socket) = await rig.Open();
        var run = pipeline.Run(Url);
        socket.Say(new { type = "end", id = run.Id, reason = "error", message = "no such file" });

        var error = await Assert.ThrowsAsync<EyePopException>(() => run.DrainAsync().WaitAsync(Soon));

        Assert.Equal((ErrorKind.CommandRejected, "end_error"), (error.Kind, error.ErrorCode));
    }

    [Fact]
    public async Task Drain_takes_the_Runs_one_reader()
    {
        var rig = new Rig();
        var (pipeline, _) = await rig.Open();
        var run = pipeline.Run(Url);
        _ = run.Messages();

        await Assert.ThrowsAsync<InvalidOperationException>(() => run.DrainAsync());
    }

    [Fact]
    public async Task Cancelling_a_drain_cancels_the_source()
    {
        var rig = new Rig();
        var (pipeline, socket) = await rig.Open();
        var run = pipeline.Run(Url);
        using var cancel = new CancellationTokenSource();
        var draining = run.DrainAsync(cancel.Token);

        cancel.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => draining.WaitAsync(Soon));
        Assert.Equal(run.Id, Id(await socket.SentOfType("stopSource")));
    }
}
