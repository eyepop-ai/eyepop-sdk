using EyePop.Protocol;
using Xunit;
using static EyePop.Tests.Rig;
using static EyePop.Tests.Frames;
using static EyePop.Tests.PipelineTestReading;

namespace EyePop.Tests;

/// <summary>What a Run delivers: its own messages in order, its refusal, its queue wait and its cancellation.</summary>
public class PipelineRunTests
{
    [Fact]
    public async Task Run_returns_a_Run_whose_id_is_the_id_of_its_setSource_command()
    {
        var rig = new Rig();
        var (pipeline, socket) = await rig.Open();

        var run = pipeline.Run(Url);

        var setSource = await socket.SentOfType("setSource");
        Assert.Equal(run.Id, Rig.Id(setSource));
    }

    [Fact]
    public async Task A_Run_delivers_its_messages_in_order_until_end()
    {
        var rig = new Rig();
        var (pipeline, socket) = await rig.Open();
        var run = pipeline.Run(Url);
        socket.Say(new { type = "start", id = run.Id });
        socket.Say(Rig.Prediction(run.Id, 1));
        socket.Say(new { type = "end", id = run.Id, reason = "eos" });

        var all = new List<RunMessage>();
        await foreach (var message in run.Messages()) all.Add(message);

        Assert.Equal(new[] { typeof(Start), typeof(PredictionMessage), typeof(End) }, all.Select(m => m.GetType()));
    }

    [Fact]
    public async Task Runs_read_only_their_own_messages()
    {
        var rig = new Rig();
        var (pipeline, socket) = await rig.Open();
        var first = pipeline.Run(Url);
        var second = pipeline.Run(Url);

        socket.Say(Rig.Prediction(second.Id, 2));
        socket.Say(new { type = "end", id = second.Id, reason = "eos" });
        socket.Say(Rig.Prediction(first.Id, 1));
        socket.Say(new { type = "end", id = first.Id, reason = "eos" });

        var firstPredictions = new List<Prediction>();
        await foreach (var p in first) firstPredictions.Add(p);
        Assert.Equal(1, Assert.Single(firstPredictions).Timestamp);
    }

    [Fact]
    public async Task Iterating_a_Run_skips_every_message_but_predictions()
    {
        var rig = new Rig();
        var (pipeline, socket) = await rig.Open();
        var run = pipeline.Run(Url);
        socket.Say(new { type = "start", id = run.Id });
        socket.Say(Rig.Prediction(run.Id, 7));
        socket.Say(new { type = "usage", id = run.Id, milli_compute_units = 5 });
        socket.Say(new { type = "end", id = run.Id, reason = "eos" });

        var seen = new List<long?>();
        await foreach (var p in run) seen.Add(p.Timestamp);

        Assert.Equal(new long?[] { 7 }, seen);
    }

    [Fact]
    public async Task Iterating_a_Run_fails_after_the_last_prediction_when_the_source_ends_with_reason_error()
    {
        var rig = new Rig();
        var (pipeline, socket) = await rig.Open();
        var run = pipeline.Run(Url);
        socket.Say(Rig.Prediction(run.Id, 7));
        socket.Say(new { type = "end", id = run.Id, reason = "error", message = "decode failed" });

        var seen = new List<long?>();
        var failure = await Assert.ThrowsAsync<EyePopException>(async () =>
        {
            await foreach (var p in run) seen.Add(p.Timestamp);
        });

        Assert.Equal(new long?[] { 7 }, seen);
        Assert.Equal(ErrorKind.CommandRejected, failure.Kind);
    }

    [Fact]
    public async Task A_second_reader_of_a_Run_is_a_misuse_not_an_Error()
    {
        var rig = new Rig();
        var (pipeline, _) = await rig.Open();
        var run = pipeline.Run(Url);
        _ = run.Messages();

        Assert.Throws<InvalidOperationException>(() => run.Messages());
        Assert.Throws<InvalidOperationException>(() => run.GetAsyncEnumerator());
    }

    [Fact]
    public async Task A_refused_source_fails_its_Run_with_command_rejected()
    {
        var rig = new Rig();
        var (pipeline, socket) = await rig.Open();
        var run = pipeline.Run(Url);
        socket.Say(new { type = "error", id = run.Id, error = "invalid_request", message = "bad" });

        var error = await Assert.ThrowsAsync<EyePopException>(async () => { await foreach (var _ in run.Messages()) { } });

        Assert.Equal(ErrorKind.CommandRejected, error.Kind);
        Assert.Equal("invalid_request", error.Error);
    }

    [Fact]
    public async Task A_refused_source_leaves_the_socket_open()
    {
        var rig = new Rig();
        var (pipeline, socket) = await rig.Open();
        var run = pipeline.Run(Url);
        socket.Say(new { type = "error", id = run.Id, error = "invalid_request", message = "bad" });

        await Assert.ThrowsAsync<EyePopException>(async () => { await foreach (var _ in run.Messages()) { } });

        Assert.Equal(PipelineState.Open, pipeline.Status().State);
    }

    [Fact]
    public async Task A_source_the_server_refuses_with_queue_full_waits_with_a_queued_message()
    {
        var rig = new Rig();
        var (pipeline, socket) = await rig.Open();
        var run = pipeline.Run(Url);
        socket.Say(new { type = "error", id = run.Id, error = "queue_full", message = "full" });

        await using var messages = run.Messages().GetAsyncEnumerator();

        Assert.Equal(new Queued(1, 1), await messages.NextAsync());
    }

    [Fact]
    public async Task Status_counts_a_source_waiting_in_the_queue()
    {
        var rig = new Rig();
        var (pipeline, socket) = await rig.Open();
        var run = pipeline.Run(Url);
        socket.Say(new { type = "error", id = run.Id, error = "queue_full", message = "full" });
        await using var messages = run.Messages().GetAsyncEnumerator();
        await messages.NextAsync();

        Assert.Equal(1, pipeline.Status().Waiting);
    }

    [Fact]
    public async Task A_source_waiting_in_the_queue_leaves_the_socket_open()
    {
        var rig = new Rig();
        var (pipeline, socket) = await rig.Open();
        var run = pipeline.Run(Url);
        socket.Say(new { type = "error", id = run.Id, error = "queue_full", message = "full" });
        await using var messages = run.Messages().GetAsyncEnumerator();
        await messages.NextAsync();

        Assert.Equal(PipelineState.Open, pipeline.Status().State);
    }

    [Fact]
    public async Task Cancel_sends_stopSource_for_the_Run()
    {
        var rig = new Rig();
        var (pipeline, socket) = await rig.Open();
        var run = pipeline.Run(Url);

        run.Cancel();

        var stop = await socket.SentOfType("stopSource");
        Assert.Equal(run.Id, Rig.Id(stop));
    }

    [Fact]
    public async Task A_reader_that_stops_early_cancels_the_Run()
    {
        var rig = new Rig();
        var (pipeline, socket) = await rig.Open();
        var run = pipeline.Run(Url);
        socket.Say(Rig.Prediction(run.Id, 1));

        await foreach (var _ in run.Messages()) break;

        Assert.Equal(run.Id, Rig.Id(await socket.SentOfType("stopSource")));
    }

    [Fact]
    public async Task Breaking_out_of_the_predictions_cancels_the_Run()
    {
        var rig = new Rig();
        var (pipeline, socket) = await rig.Open();
        var run = pipeline.Run(Url);
        socket.Say(Rig.Prediction(run.Id, 1));

        await foreach (var _ in run) break;

        Assert.Equal(run.Id, Rig.Id(await socket.SentOfType("stopSource")));
    }

    [Fact]
    public async Task A_Run_read_to_its_end_sends_no_stopSource()
    {
        var rig = new Rig();
        var (pipeline, socket) = await rig.Open();
        var run = pipeline.Run(Url);
        socket.Say(Rig.Prediction(run.Id, 1));
        socket.Say(new { type = "end", id = run.Id, reason = "eos" });

        await foreach (var _ in run) { }
        // Frames go out in order, so a stopSource from the loop would be sent before this ping.
        _ = pipeline.PingAsync();
        await socket.SentOfType("ping");

        Assert.DoesNotContain(socket.SentJson, frame => Type(frame) == "stopSource");
    }

    [Fact]
    public async Task A_cancelled_token_cancels_the_Run()
    {
        var rig = new Rig();
        var (pipeline, socket) = await rig.Open();
        var run = pipeline.Run(Url);
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
        {
            await foreach (var _ in run.WithCancellation(cts.Token)) { }
        });

        Assert.Equal(run.Id, Rig.Id(await socket.SentOfType("stopSource")));
    }

    [Fact]
    public async Task A_cancelled_Run_ends_with_reason_stopped()
    {
        var rig = new Rig();
        var (pipeline, socket) = await rig.Open();
        var run = pipeline.Run(Url);
        var messages = run.Messages().GetAsyncEnumerator();
        var next = messages.MoveNextAsync().AsTask();
        run.Cancel();
        await socket.SentOfType("stopSource");

        socket.Say(new { type = "end", id = run.Id, reason = "stopped" });

        Assert.True(await next);
        var end = Assert.IsType<End>(messages.Current);
        Assert.Equal(EndReason.Stopped, end.Reason);
        Assert.False(await messages.MoveNextAsync());
    }
}
