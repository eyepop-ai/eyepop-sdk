using EyePop.Protocol;
using Xunit;
using static EyePop.Tests.Rig;
using static EyePop.Tests.Frames;
using static EyePop.Tests.PipelineTestReading;

namespace EyePop.Tests;

public class PipelineRunTests
{
    [Fact]
    public async Task A_Run_delivers_its_messages_in_order_until_end()
    {
        var rig = new Rig();
        var (pipeline, socket) = await rig.Open();
        var run = pipeline.Run(UrlSource);
        socket.Say(new { type = "start", id = run.Id });
        socket.Say(Rig.Prediction(run.Id, 1));
        socket.Say(new { type = "end", id = run.Id, reason = "eos" });

        var all = new List<RunMessage>();
        await foreach (var message in run.Messages()) all.Add(message);

        Assert.Equal(new[] { typeof(StartMessage), typeof(PredictionMessage), typeof(EndMessage) }, all.Select(m => m.GetType()));
    }

    [Fact]
    public async Task Runs_read_only_their_own_messages()
    {
        var rig = new Rig();
        var (pipeline, socket) = await rig.Open();
        var first = pipeline.Run(UrlSource);
        var second = pipeline.Run(UrlSource);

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
        var run = pipeline.Run(UrlSource);
        socket.Say(new { type = "start", id = run.Id });
        socket.Say(Rig.Prediction(run.Id, 7));
        socket.Say(new { type = "usage", id = run.Id, milli_compute_units = 5 });
        socket.Say(new { type = "end", id = run.Id, reason = "eos" });

        var seen = new List<long?>();
        await foreach (var p in run) seen.Add(p.Timestamp);

        Assert.Equal(new long?[] { 7 }, seen);
    }

    [Theory]
    [InlineData("predictions")]
    [InlineData("drain")]
    public async Task A_source_that_ends_with_reason_error_fails_the_read_after_what_came_before_it(string view)
    {
        var rig = new Rig();
        var (pipeline, socket) = await rig.Open();
        var run = pipeline.Run(UrlSource);
        socket.Say(Rig.Prediction(run.Id, 7));
        socket.Say(new { type = "end", id = run.Id, reason = "error", message = "decode failed" });

        var seen = new List<long?>();
        var failure = await Assert.ThrowsAsync<EyePopException>(() => (view == "drain"
            ? run.DrainAsync()
            : Task.Run(async () => { await foreach (var p in run) seen.Add(p.Timestamp); })).WaitAsync(TimeSpan.FromSeconds(5)));

        Assert.Equal((ErrorKind.CommandRejected, "end_error"), (failure.Kind, failure.ErrorCode));
        Assert.Equal(view == "drain" ? [] : [7L], seen);
    }

    [Fact]
    public async Task A_second_reader_of_a_Run_is_a_misuse_not_an_Error()
    {
        var rig = new Rig();
        var (pipeline, _) = await rig.Open();
        var run = pipeline.Run(UrlSource);
        _ = run.Messages();

        Assert.Throws<InvalidOperationException>(() => run.Messages());
        Assert.Throws<InvalidOperationException>(() => run.GetAsyncEnumerator());
        await Assert.ThrowsAsync<InvalidOperationException>(() => run.DrainAsync());
    }

    [Fact]
    public async Task A_refused_source_fails_its_Run_with_command_rejected_and_leaves_the_socket_open()
    {
        var rig = new Rig();
        var (pipeline, socket) = await rig.Open();
        var run = pipeline.Run(UrlSource);
        socket.Say(new { type = "error", id = run.Id, error = "invalid_request", message = "bad" });

        var error = await Assert.ThrowsAsync<EyePopException>(async () => { await foreach (var _ in run.Messages()) { } });

        Assert.Equal(ErrorKind.CommandRejected, error.Kind);
        Assert.Equal("invalid_request", error.ErrorCode);
        Assert.Equal(PipelineState.Open, pipeline.Status().State);
    }

    [Fact]
    public async Task A_source_the_server_refuses_with_queue_full_waits_with_a_queued_message_on_an_open_socket()
    {
        var rig = new Rig();
        var (pipeline, socket) = await rig.Open();
        var run = pipeline.Run(UrlSource);
        socket.Say(new { type = "error", id = run.Id, error = "queue_full", message = "full" });

        await using var messages = run.Messages().GetAsyncEnumerator();

        Assert.Equal(new QueuedMessage(1, 1), await messages.NextAsync());
        Assert.Equal(1, pipeline.Status().Waiting);
        Assert.Equal(PipelineState.Open, pipeline.Status().State);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Cancel_sends_stopSource_for_the_Run_which_ends_with_reason_stopped(bool readerWaiting)
    {
        var rig = new Rig();
        var (pipeline, socket) = await rig.Open();
        var run = pipeline.Run(UrlSource);
        var messages = readerWaiting ? run.Messages().GetAsyncEnumerator() : null;
        var next = messages?.MoveNextAsync().AsTask();

        run.Cancel();

        Assert.Equal(run.Id, Rig.Id(await socket.SentOfType("stopSource")));
        messages ??= run.Messages().GetAsyncEnumerator();
        socket.Say(new { type = "end", id = run.Id, reason = "stopped" });
        Assert.True(await (next ?? messages.MoveNextAsync().AsTask()).WaitAsync(TimeSpan.FromSeconds(5)));
        var end = Assert.IsType<EndMessage>(messages.Current);
        Assert.Equal(EndMessageReason.Stopped, end.Reason);
        Assert.False(await messages.MoveNextAsync());
    }

    [Theory]
    [InlineData("messages")]
    [InlineData("predictions")]
    public async Task A_reader_that_stops_early_cancels_the_Run(string view)
    {
        var rig = new Rig();
        var (pipeline, socket) = await rig.Open();
        var run = pipeline.Run(UrlSource);
        socket.Say(Rig.Prediction(run.Id, 1));

        if (view == "messages")
        {
            await foreach (var _ in run.Messages()) break;
        }
        else
        {
            await foreach (var _ in run) break;
        }

        Assert.Equal(run.Id, Rig.Id(await socket.SentOfType("stopSource")));
    }

    [Fact]
    public async Task A_Run_read_to_its_end_sends_no_stopSource()
    {
        var rig = new Rig();
        var (pipeline, socket) = await rig.Open();
        var run = pipeline.Run(UrlSource);
        socket.Say(Rig.Prediction(run.Id, 1));
        socket.Say(new { type = "end", id = run.Id, reason = "eos" });

        await foreach (var _ in run) { }
        // Frames go out in order, so a stopSource from the loop would be sent before this ping.
        _ = pipeline.PingAsync();
        await socket.SentOfType("ping");

        Assert.DoesNotContain(socket.SentJson, frame => Type(frame) == "stopSource");
    }

    [Theory]
    [InlineData("predictions")]
    [InlineData("drain")]
    public async Task A_cancelled_token_cancels_the_Run(string view)
    {
        var rig = new Rig();
        var (pipeline, socket) = await rig.Open();
        var run = pipeline.Run(UrlSource);
        using var cancel = new CancellationTokenSource();
        Task reading;
        if (view == "drain")
        {
            // Cancelled while the drain waits.
            reading = run.DrainAsync(cancel.Token);
            await cancel.CancelAsync();
        }
        else
        {
            // Cancelled before the loop starts.
            await cancel.CancelAsync();
            reading = Task.Run(async () => { await foreach (var _ in run.WithCancellation(cancel.Token)) { } });
        }

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => reading.WaitAsync(TimeSpan.FromSeconds(5)));

        Assert.Equal(run.Id, Rig.Id(await socket.SentOfType("stopSource")));
    }
}
