using System.Text.Json.Nodes;
using EyePop.Core;
using EyePop.Protocol;
using Xunit;
using static EyePop.Tests.Rig;
using static EyePop.Tests.Frames;

namespace EyePop.Tests;

/// <summary>Races between a socket, its replacement and the Pipeline's own background work.</summary>
public class PipelineHardeningTests
{
    private class TrackedStream(int length) : MemoryStream(new byte[length])
    {
        public volatile bool Closed;

        protected override void Dispose(bool disposing)
        {
            Closed = true;
            base.Dispose(disposing);
        }
    }

    private static Source Chunked(Func<Stream> open) => new(new Media.Upload("video/mp4", UploadContent.FromStream(open)));

    [Fact]
    public async Task A_read_that_outlives_its_socket_does_not_cost_the_new_socket_a_second_open_of_the_stream()
    {
        var rig = new Rig();
        var (pipeline, first) = await rig.Open();
        using var gate = new ManualResetEventSlim();
        var opens = 0;
        // The first stream is short, so its late read ends the upload: that is the read that must not evict the new socket's reader.
        var job = pipeline.SetSource(Chunked(() =>
        {
            if (Interlocked.Increment(ref opens) == 1)
            {
                gate.Wait();
                return new MemoryStream(new byte[100]);
            }
            return new MemoryStream(new byte[100_000]);
        }));
        var messages = job.Messages().GetAsyncEnumerator();
        var next = messages.MoveNextAsync().AsTask();
        await first.SentOfType("setSource");
        first.Say(new { type = "send", id = job.Id, credit = 70_000 });
        await Eventually.True(() => opens == 1);

        first.Close(1001, "going away");
        Assert.True(await next);
        await rig.AdvanceUntilConnect();
        var second = await rig.Sockets.Socket(1);
        await Rig.Answer(second, "setPop");
        await second.SentOfType("setSource");
        second.Say(new { type = "send", id = job.Id, credit = 70_000 });
        await Eventually.True(() => second.Sent.OfType<BinaryFrame>().Count() == 2);
        gate.Set();
        second.Say(new { type = "credit", id = job.Id, bytes = 40_000 });
        await second.SentOfType("uploaded");

        Assert.Equal(2, opens);
        Assert.Equal(new[] { 65_536, 4_464, 30_000 }, second.Sent.OfType<BinaryFrame>().Select(f => f.Bytes.Length - 1).ToArray());
        Assert.Empty(first.Sent.OfType<BinaryFrame>());
    }

    [Fact]
    public async Task A_reconnect_sends_an_upload_again_from_its_first_byte_by_opening_the_stream_again()
    {
        var rig = new Rig();
        var (pipeline, first) = await rig.Open();
        var opens = 0;
        var job = pipeline.SetSource(Chunked(() =>
        {
            Interlocked.Increment(ref opens);
            return new MemoryStream(Enumerable.Range(0, 1000).Select(i => (byte)i).ToArray());
        }));
        var messages = job.Messages().GetAsyncEnumerator();
        var next = messages.MoveNextAsync().AsTask();
        await first.SentOfType("setSource");
        first.Say(new { type = "send", id = job.Id, credit = 400 });
        await Eventually.True(() => first.Sent.OfType<BinaryFrame>().Any());

        first.Close(1001, "going away");
        Assert.True(await next);
        await rig.AdvanceUntilConnect();
        var second = await rig.Sockets.Socket(1);
        await Rig.Answer(second, "setPop");
        await second.SentOfType("setSource");
        second.Say(new { type = "send", id = job.Id, credit = 2000 });
        await second.SentOfType("uploaded");

        Assert.Equal(2, opens);
        var resent = second.Sent.OfType<BinaryFrame>().Single().Bytes.Span[1..].ToArray();
        Assert.Equal(1000, resent.Length);
        Assert.Equal(0, resent[0]);
    }

    [Fact]
    public async Task A_stream_failing_after_its_socket_was_replaced_does_not_stop_the_source_on_the_new_socket()
    {
        var rig = new Rig();
        var (pipeline, first) = await rig.Open();
        using var gate = new ManualResetEventSlim();
        var opens = 0;
        var job = pipeline.SetSource(Chunked(() =>
        {
            if (Interlocked.Increment(ref opens) == 1)
            {
                gate.Wait();
                throw new IOException("old read failed late");
            }
            return new MemoryStream(new byte[10]);
        }));
        var messages = job.Messages().GetAsyncEnumerator();
        var next = messages.MoveNextAsync().AsTask();
        await first.SentOfType("setSource");
        first.Say(new { type = "send", id = job.Id, credit = 100 });
        await Eventually.True(() => opens == 1);
        first.Close(1001, "going away");
        Assert.True(await next);
        await rig.AdvanceUntilConnect();
        var second = await rig.Sockets.Socket(1);
        await Rig.Answer(second, "setPop");
        await second.SentOfType("setSource");

        gate.Set();
        await Eventually.Settle();

        Assert.DoesNotContain(second.SentJson, j => Type(j) == "stopSource");
        Assert.Equal(PipelineState.Open, pipeline.Status().State);
    }

    [Theory]
    [InlineData("http")]
    [InlineData("cancelled")]
    [InlineData("io")]
    public async Task A_stream_that_fails_to_open_ends_the_Job_at_once_with_that_failure_and_sends_nothing_for_it(string kind)
    {
        var rig = new Rig();
        var (pipeline, socket) = await rig.Open();
        Exception failure = kind switch
        {
            "http" => new HttpRequestException("download failed"),
            "cancelled" => new TaskCanceledException("the caller's own timeout"),
            _ => new IOException("disk gone"),
        };
        var content = UploadContent.FromStream(() => throw failure, 10);

        var job = pipeline.SetSource(new Source(new Media.Upload("image/jpeg", content)));

        var error = await Assert.ThrowsAnyAsync<Exception>(async () => { await foreach (var _ in job.Messages()) { } });
        Assert.Same(failure, error);
        Assert.DoesNotContain(socket.SentJson, j => Type(j) is "setSource" or "stopSource");
    }

    [Fact]
    public async Task The_stream_of_a_source_is_closed_when_its_Job_ends()
    {
        var rig = new Rig();
        var (pipeline, socket) = await rig.Open();
        var stream = new TrackedStream(10_000);
        var job = pipeline.SetSource(Chunked(() => stream));
        var messages = job.Messages().GetAsyncEnumerator();
        _ = messages.MoveNextAsync();
        await socket.SentOfType("setSource");
        socket.Say(new { type = "send", id = job.Id, credit = 100 });
        await Eventually.True(() => socket.Sent.OfType<BinaryFrame>().Any());

        job.Cancel();
        await socket.SentOfType("stopSource");
        socket.Say(new { type = "end", id = job.Id, reason = "stopped" });

        await Eventually.True(() => stream.Closed);
    }

    [Fact]
    public async Task The_stream_of_a_source_is_closed_when_its_socket_is_replaced()
    {
        var rig = new Rig();
        var (pipeline, socket) = await rig.Open();
        var stream = new TrackedStream(10_000);
        var job = pipeline.SetSource(Chunked(() => stream));
        var next = job.Messages().GetAsyncEnumerator().MoveNextAsync().AsTask();
        await socket.SentOfType("setSource");
        socket.Say(new { type = "send", id = job.Id, credit = 100 });
        await Eventually.True(() => socket.Sent.OfType<BinaryFrame>().Any());

        socket.Close(1001, "going away");
        await next;

        await Eventually.True(() => stream.Closed);
    }

    [Fact]
    public async Task The_stream_of_a_source_is_closed_when_the_Pipeline_closes()
    {
        var rig = new Rig();
        var (pipeline, socket) = await rig.Open();
        var stream = new TrackedStream(10_000);
        var job = pipeline.SetSource(Chunked(() => stream));
        _ = job.Messages().GetAsyncEnumerator().MoveNextAsync();
        await socket.SentOfType("setSource");
        socket.Say(new { type = "send", id = job.Id, credit = 100 });
        await Eventually.True(() => socket.Sent.OfType<BinaryFrame>().Any());

        await pipeline.CloseAsync();

        Assert.True(stream.Closed);
    }

    private sealed class BlockingDisposeStream : MemoryStream
    {
        public readonly ManualResetEventSlim Entered = new();
        public readonly ManualResetEventSlim Release = new();

        public BlockingDisposeStream() : base(new byte[10_000]) { }

        protected override void Dispose(bool disposing)
        {
            Entered.Set();
            Release.Wait();
            base.Dispose(disposing);
        }
    }

    // A caller's stream whose Dispose blocks must not stall the Pipeline: Status() from another thread has to answer meanwhile.
    private static async Task AssertPipelineAnswersWhileDisposeBlocks(Pipeline pipeline, BlockingDisposeStream stream)
    {
        try
        {
            await Task.Run(() => stream.Entered.Wait(TimeSpan.FromSeconds(5))).WaitAsync(TimeSpan.FromSeconds(10));
            Assert.True(stream.Entered.IsSet);
            var status = Task.Run(pipeline.Status);
            await status.WaitAsync(TimeSpan.FromSeconds(2));
        }
        finally
        {
            stream.Release.Set();
        }
    }

    private static async Task<(Job, FakeSocket)> UploadInFlight(Pipeline pipeline, FakeSocket socket, BlockingDisposeStream stream)
    {
        var job = pipeline.SetSource(Chunked(() => stream));
        _ = job.Messages().GetAsyncEnumerator().MoveNextAsync();
        await socket.SentOfType("setSource");
        socket.Say(new { type = "send", id = job.Id, credit = 100 });
        await Eventually.True(() => socket.Sent.OfType<BinaryFrame>().Any());
        return (job, socket);
    }

    [Fact]
    public async Task A_stream_whose_Dispose_blocks_does_not_stall_the_Pipeline_when_its_Job_ends()
    {
        var rig = new Rig();
        var (pipeline, socket) = await rig.Open();
        var stream = new BlockingDisposeStream();
        var (job, _) = await UploadInFlight(pipeline, socket, stream);

        job.Cancel();
        await socket.SentOfType("stopSource");
        socket.Say(new { type = "end", id = job.Id, reason = "stopped" });

        await AssertPipelineAnswersWhileDisposeBlocks(pipeline, stream);
    }

    [Fact]
    public async Task CloseAsync_waits_for_a_stream_whose_Dispose_blocks()
    {
        var rig = new Rig();
        var (pipeline, socket) = await rig.Open();
        var stream = new BlockingDisposeStream();
        await UploadInFlight(pipeline, socket, stream);

        var close = pipeline.CloseAsync();
        try
        {
            Assert.True(stream.Entered.Wait(TimeSpan.FromSeconds(5)));
            await Task.Delay(200);
            Assert.False(close.IsCompleted);
        }
        finally
        {
            stream.Release.Set();
        }

        await close.WaitAsync(TimeSpan.FromSeconds(5));
    }

    private sealed class ThrowingDisposeStream : MemoryStream
    {
        public ThrowingDisposeStream() : base(new byte[10_000]) { }

        protected override void Dispose(bool disposing) => throw new IOException("dispose failed");
    }

    [Fact]
    public async Task A_stream_whose_Dispose_throws_fails_neither_the_Pipeline_nor_CloseAsync()
    {
        var rig = new Rig();
        var (pipeline, socket) = await rig.Open();
        var job = pipeline.SetSource(Chunked(() => new ThrowingDisposeStream()));
        _ = job.Messages().GetAsyncEnumerator().MoveNextAsync();
        await socket.SentOfType("setSource");
        socket.Say(new { type = "send", id = job.Id, credit = 100 });
        await Eventually.True(() => socket.Sent.OfType<BinaryFrame>().Any());

        await pipeline.CloseAsync().WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(PipelineState.Closed, pipeline.Status().State);
        Assert.Null(pipeline.Status().LastError);
    }

    [Fact]
    public async Task A_stream_whose_Dispose_blocks_does_not_stall_the_Pipeline_when_its_socket_is_replaced()
    {
        var rig = new Rig();
        var (pipeline, socket) = await rig.Open();
        var stream = new BlockingDisposeStream();
        await UploadInFlight(pipeline, socket, stream);

        socket.Close(1001, "going away");

        await AssertPipelineAnswersWhileDisposeBlocks(pipeline, stream);
    }

    [Fact]
    public async Task A_stream_whose_Dispose_blocks_does_not_stall_the_Pipeline_when_its_upload_ends()
    {
        var rig = new Rig();
        var (pipeline, socket) = await rig.Open();
        var stream = new BlockingDisposeStream();
        var job = pipeline.SetSource(Chunked(() => stream));
        _ = job.Messages().GetAsyncEnumerator().MoveNextAsync();
        await socket.SentOfType("setSource");
        // More credit than the stream holds: the read reaches the end of the stream, which ends the upload.
        socket.Say(new { type = "send", id = job.Id, credit = 20_000 });

        await AssertPipelineAnswersWhileDisposeBlocks(pipeline, stream);
    }

    [Fact]
    public async Task A_message_a_replaced_socket_still_delivers_is_dropped()
    {
        var rig = new Rig();
        rig.Sockets.NextIgnoresToken = true;
        var (pipeline, first) = await rig.Open();
        var job = pipeline.SetSource(LiveUrl);
        var messages = job.Messages().GetAsyncEnumerator();
        var next = messages.MoveNextAsync().AsTask();
        await first.SentOfType("setSource");
        first.FailSends = true;
        pipeline.PingAsync().ContinueWith(_ => { }).Ignore();
        Assert.True(await next);
        Assert.IsType<Reconnecting>(messages.Current);
        await rig.AdvanceUntilConnect();
        var second = await rig.Sockets.Socket(1);
        await Rig.Answer(second, "setPop");
        Assert.IsType<Reconnected>((await Take(messages)));

        first.Say(Rig.Prediction(job.Id, 99));
        second.Say(Rig.Prediction(job.Id, 1));

        var prediction = Assert.IsType<PredictionMessage>(await Take(messages));
        Assert.Equal(1, prediction.Prediction.Timestamp);
    }

    [Fact]
    public async Task A_failure_a_replaced_socket_reports_late_does_not_end_the_new_one()
    {
        var rig = new Rig();
        rig.Sockets.NextIgnoresToken = true;
        var (pipeline, first) = await rig.Open();
        var job = pipeline.SetSource(LiveUrl);
        var messages = job.Messages().GetAsyncEnumerator();
        var next = messages.MoveNextAsync().AsTask();
        await first.SentOfType("setSource");
        first.FailSends = true;
        pipeline.PingAsync().ContinueWith(_ => { }).Ignore();
        Assert.True(await next);
        await rig.AdvanceUntilConnect();
        var second = await rig.Sockets.Socket(1);
        await Rig.Answer(second, "setPop");
        Assert.IsType<Reconnected>(await Take(messages));

        first.Close(1008, "unexpected_bytes");
        second.Say(Rig.Prediction(job.Id, 1));

        Assert.IsType<PredictionMessage>(await Take(messages));
        Assert.Equal(PipelineState.Open, pipeline.Status().State);
    }

    [Fact]
    public async Task A_cancelled_command_no_longer_keeps_the_socket_being_read_and_its_late_answer_is_ignored()
    {
        var rig = new Rig();
        var (pipeline, socket) = await rig.Open();
        using var cancel = new CancellationTokenSource();
        var ping = pipeline.PingAsync(cancel.Token);
        var frame = await socket.SentOfType("ping");
        await Eventually.True(() => socket.ReceiveCalls == socket.Received + 1);

        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ping);
        var calls = socket.ReceiveCalls;
        socket.Say(new { type = "pong", id = "unrelated" });
        await Eventually.True(() => socket.Received == calls);
        await Eventually.Settle();
        Assert.Equal(calls, socket.ReceiveCalls);

        // A second command makes the reader run again, so the old answer is actually read.
        var second = pipeline.PingAsync();
        var secondFrame = await socket.SentOfType("ping", 1);
        socket.Say(new { type = "pong", id = Rig.Id(frame) });
        socket.Say(new { type = "pong", id = Rig.Id(secondFrame) });
        await second.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.True(ping.IsCanceled);
        Assert.Equal(PipelineState.Open, pipeline.Status().State);
    }

    [Fact]
    public async Task A_command_whose_token_is_already_cancelled_sends_nothing()
    {
        var rig = new Rig();
        var (pipeline, socket) = await rig.Open();
        using var cancel = new CancellationTokenSource();
        cancel.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pipeline.PingAsync(cancel.Token));
        await Eventually.Settle();

        Assert.DoesNotContain(socket.SentJson, j => j["type"]!.GetValue<string>() == "ping");
    }

    private static async Task<JobMessage> Take(IAsyncEnumerator<JobMessage> messages)
    {
        Assert.True(await messages.MoveNextAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5)));
        return messages.Current;
    }

    [Fact]
    public async Task An_upgrade_that_never_answers_times_out_and_is_retried_with_backoff()
    {
        var rig = new Rig();
        var (pipeline, first) = await rig.Open();
        var job = pipeline.SetSource(LiveUrl);
        var messages = job.Messages().GetAsyncEnumerator();
        var next = messages.MoveNextAsync().AsTask();
        rig.Sockets.HangNext();
        first.Close(1001, "going away");
        Assert.True(await next);
        await rig.AdvanceUntilConnect();

        await rig.Elapse(TimeSpan.FromSeconds(31));

        var retry = Assert.IsType<Reconnecting>(await Take(messages));
        Assert.Equal(ErrorKind.ConnectionFailed, retry.Cause.Kind);
        Assert.Equal(2, retry.Attempt);
    }

    [Fact]
    public async Task A_transport_that_throws_something_unexpected_is_retried_not_lost()
    {
        var rig = new Rig();
        var (pipeline, first) = await rig.Open();
        var job = pipeline.SetSource(LiveUrl);
        var messages = job.Messages().GetAsyncEnumerator();
        var next = messages.MoveNextAsync().AsTask();
        rig.Sockets.BreakNext();
        first.Close(1001, "going away");
        Assert.True(await next);
        await rig.AdvanceUntilConnect();

        var retry = Assert.IsType<Reconnecting>(await Take(messages));

        Assert.Equal(ErrorKind.ConnectionFailed, retry.Cause.Kind);
    }

    [Fact]
    public async Task An_exchange_that_throws_something_unexpected_is_attempted_again()
    {
        var rig = new Rig();
        var (pipeline, first) = await rig.Open(exchange: true);
        var job = pipeline.SetSource(LiveUrl);
        var messages = job.Messages().GetAsyncEnumerator();
        var next = messages.MoveNextAsync().AsTask();
        rig.Exchange.BreakNext();
        first.Close(1008, "credential_expired");
        Assert.True(await next);

        var retry = Assert.IsType<Reconnecting>(await Take(messages));
        await rig.AdvanceUntilConnect();
        await rig.Sockets.Socket(1);

        Assert.Equal(ErrorKind.ConnectionFailed, retry.Cause.Kind);
        // The first exchange, the one that threw, and the retry: the forced exchange is still owed.
        Assert.Equal(3, rig.Exchange.Calls);
    }

    [Fact]
    public async Task A_socket_whose_receive_throws_something_unexpected_is_replaced()
    {
        var rig = new Rig();
        var (pipeline, first) = await rig.Open();
        var job = pipeline.SetSource(LiveUrl);
        var messages = job.Messages().GetAsyncEnumerator();
        var next = messages.MoveNextAsync().AsTask();
        await Eventually.True(() => first.SentJson.Any(j => Type(j) == "setSource"));

        // The receive that is pending returns this message; the next one throws.
        first.ThrowOnReceive = new InvalidOperationException("a bug in the transport");
        first.Say(Rig.Prediction(job.Id, 1));

        Assert.True(await next);
        Assert.IsType<PredictionMessage>(messages.Current);
        Assert.IsType<Reconnecting>(await Take(messages));
    }

    [Fact]
    public async Task Close_cannot_hang_on_a_socket_that_never_finishes_sending()
    {
        var rig = new Rig();
        var (pipeline, socket) = await rig.Open();
        socket.BlockSends = true;

        var closing = pipeline.CloseAsync();
        await Eventually.Settle();
        Assert.False(closing.IsCompleted);
        await rig.Elapse(TimeSpan.FromSeconds(6));

        await closing.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(socket.Disposed);
    }

    [Fact]
    public async Task Close_flushes_quit_before_it_closes_the_socket()
    {
        var rig = new Rig();
        var (pipeline, socket) = await rig.Open();

        await pipeline.CloseAsync();

        Assert.Equal("quit", Type(socket.SentJson.Last()));
        Assert.True(socket.Disposed);
    }

    [Fact]
    public async Task A_socket_that_opens_after_Close_is_closed_before_Close_returns()
    {
        var rig = new Rig();
        var release = new TaskCompletionSource();
        rig.Sockets.Hold = release.Task;
        using var cancel = new CancellationTokenSource();
        var connecting = Pipeline.ConnectAsync(Rig.LocalConfig, Rig.EmptyPop, rig.Deps(), cancel.Token);
        await Eventually.True(() => rig.Sockets.Attempts == 1);

        cancel.Cancel();
        release.SetResult();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => connecting);

        Assert.True(rig.Sockets.Opened.Single().Disposed);
    }

    [Fact]
    public async Task Close_during_a_resend_delay_does_not_wait_for_it()
    {
        var rig = new Rig();
        var (pipeline, socket) = await rig.Open();
        var job = pipeline.SetSource(LiveUrl);
        var messages = job.Messages().GetAsyncEnumerator();
        var next = messages.MoveNextAsync().AsTask();
        var setSource = await socket.SentOfType("setSource");
        socket.Say(new { type = "end", id = Rig.Id(setSource), reason = "eos" });
        await Eventually.True(() => rig.Time.HasTimerWithin(TimeSpan.FromSeconds(2)));

        await pipeline.CloseAsync().WaitAsync(TimeSpan.FromSeconds(5));

        Assert.False(await next);
    }

    [Fact]
    public async Task A_socket_that_already_failed_is_closed_at_once_when_the_Pipeline_goes_idle_even_if_its_writer_is_stuck()
    {
        var rig = new Rig();
        var (pipeline, socket) = await rig.Open();
        socket.BlockSends = true;
        var ping = pipeline.PingAsync().ContinueWith(_ => { });
        await Eventually.Settle();

        socket.Close(1008, "unexpected_bytes");
        await ping;
        await Eventually.True(() => pipeline.Status().State == PipelineState.Idle);

        // No time passes: a drain of the dead socket would hold Close for the drain limit.
        await pipeline.CloseAsync().WaitAsync(TimeSpan.FromSeconds(3));
        Assert.True(socket.Disposed);
    }

    [Fact]
    public async Task A_socket_is_closed_when_the_core_choked_on_its_open()
    {
        var rig = new Rig();
        rig.Sockets.OnConnected = rig.Time.ThrowOnNextNow;
        using var cancel = new CancellationTokenSource();
        var connecting = Pipeline.ConnectAsync(Rig.LocalConfig, Rig.EmptyPop, rig.Deps(), cancel.Token);

        var first = await rig.Sockets.Socket(0);

        await Eventually.True(() => first.Disposed);
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => connecting);
    }

    [Fact]
    public async Task A_disposed_Job_does_not_stall_the_Jobs_that_are_read()
    {
        var rig = new Rig();
        var (pipeline, socket) = await rig.Open();
        var abandoned = pipeline.SetSource(Url);
        var read = pipeline.SetSource(Url);
        var messages = read.Messages().GetAsyncEnumerator();
        var next = messages.MoveNextAsync().AsTask();

        await abandoned.DisposeAsync();
        for (var i = 0; i < 300; i++) socket.Say(Rig.Prediction(abandoned.Id, i));
        socket.Say(Rig.Prediction(read.Id, 7));

        Assert.True(await next.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(0, abandoned.Buffered);
    }

    [Fact]
    public async Task A_Job_whose_reader_stopped_does_not_stall_the_Jobs_that_are_read_and_buffers_nothing_more()
    {
        var rig = new Rig();
        var (pipeline, socket) = await rig.Open();
        var left = pipeline.SetSource(Url);
        var read = pipeline.SetSource(Url);
        var leftMessages = left.Messages().GetAsyncEnumerator();
        var leftNext = leftMessages.MoveNextAsync().AsTask();
        socket.Say(Rig.Prediction(left.Id, 0));
        Assert.True(await leftNext);
        await leftMessages.DisposeAsync();
        var messages = read.Messages().GetAsyncEnumerator();
        var next = messages.MoveNextAsync().AsTask();

        for (var i = 0; i < 300; i++) socket.Say(Rig.Prediction(left.Id, i));
        socket.Say(Rig.Prediction(read.Id, 7));

        Assert.True(await next.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(0, left.Buffered);
    }

    [Fact]
    public async Task A_Job_that_ends_its_enumeration_no_longer_makes_the_reader_run()
    {
        var rig = new Rig();
        var (pipeline, socket) = await rig.Open();
        var job = pipeline.SetSource(Url);
        var other = pipeline.SetSource(Url);
        var messages = job.Messages().GetAsyncEnumerator();
        var next = messages.MoveNextAsync().AsTask();
        socket.Say(Rig.Prediction(job.Id, 0));
        Assert.True(await next);
        await messages.DisposeAsync();
        var before = socket.Received;
        // The receive that was already pending takes one more message; after that the reader waits.
        socket.Say(Rig.Prediction(other.Id, 1));
        await Eventually.True(() => socket.Received == before + 1);
        socket.Say(Rig.Prediction(other.Id, 2));
        await Eventually.Settle();

        Assert.Equal(before + 1, socket.Received);
    }

    [Fact]
    public async Task A_Job_that_filled_its_buffer_and_is_then_disposed_lets_the_reader_run_again()
    {
        var rig = new Rig();
        var (pipeline, socket) = await rig.Open();
        var stalled = pipeline.SetSource(Url);
        var read = pipeline.SetSource(Url);
        var messages = read.Messages().GetAsyncEnumerator();
        var next = messages.MoveNextAsync().AsTask();
        var before = socket.Received;
        for (var i = 0; i < 300; i++) socket.Say(Rig.Prediction(stalled.Id, i));
        await Eventually.True(() => socket.Received - before == 256);
        socket.Say(Rig.Prediction(read.Id, 7));
        await Eventually.Settle();
        Assert.False(next.IsCompleted);

        await stalled.DisposeAsync();

        Assert.True(await next.WaitAsync(TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public async Task The_callers_stream_is_opened_outside_the_Pipelines_lock()
    {
        var rig = new Rig();
        var (pipeline, socket) = await rig.Open();
        bool? free = null;
        var content = UploadContent.FromStream(() =>
        {
            // Sending a command steps the core under the lock: from another thread it returns only if this thread does not hold it.
            free = Task.Run(() => { _ = pipeline.PingAsync(); }).Wait(TimeSpan.FromSeconds(2));
            return new MemoryStream(new byte[10]);
        }, 10);

        pipeline.SetSource(new Source(new Media.Upload("image/jpeg", content)));
        await Eventually.True(() => free is not null);

        Assert.True(free);
    }

    private sealed class HangingStream : Stream
    {
        public volatile bool Reading;

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
        {
            Reading = true;
            await Task.Delay(Timeout.Infinite, ct);
            return 0;
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    [Fact]
    public async Task Close_cancels_a_read_of_the_callers_stream_that_is_waiting()
    {
        var rig = new Rig();
        var (pipeline, socket) = await rig.Open();
        var stream = new HangingStream();
        var job = pipeline.SetSource(Chunked(() => stream));
        _ = job.Messages().GetAsyncEnumerator().MoveNextAsync();
        await socket.SentOfType("setSource");
        socket.Say(new { type = "send", id = job.Id, credit = 100 });
        await Eventually.True(() => stream.Reading);

        await pipeline.CloseAsync().WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(PipelineState.Closed, pipeline.Status().State);
    }

    private sealed class BrokenStream : TrackedStream
    {
        public BrokenStream() : base(10) { }

        public override int Read(byte[] buffer, int offset, int count) => throw new IOException("read failed");
        public override int Read(Span<byte> buffer) => throw new IOException("read failed");
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default) => throw new IOException("read failed");
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken ct) => throw new IOException("read failed");
    }

    [Fact]
    public async Task A_stream_that_fails_while_it_is_read_is_closed()
    {
        var rig = new Rig();
        var (pipeline, socket) = await rig.Open();
        var stream = new BrokenStream();
        var job = pipeline.SetSource(Chunked(() => stream));
        _ = job.Messages().GetAsyncEnumerator().MoveNextAsync();
        await socket.SentOfType("setSource");

        socket.Say(new { type = "send", id = job.Id, credit = 100 });
        await socket.SentOfType("stopSource");

        await Eventually.True(() => stream.Closed);
    }

    [Theory]
    [InlineData("messages", "stopped")]
    [InlineData("messages", "error")]
    [InlineData("predictions", "stopped")]
    [InlineData("predictions", "error")]
    public async Task A_Job_whose_stream_failed_completes_with_that_exception_through_either_view_whatever_the_server_ends_with(string view, string reason)
    {
        var rig = new Rig();
        var (pipeline, socket) = await rig.Open();
        var stream = new BrokenStream();
        var job = pipeline.SetSource(Chunked(() => stream));
        var read = Drain(job, view);
        await socket.SentOfType("setSource");

        socket.Say(new { type = "send", id = job.Id, credit = 100 });
        await socket.SentOfType("stopSource");
        socket.Say(new { type = "end", id = job.Id, reason });

        var error = await Assert.ThrowsAsync<IOException>(() => read);
        Assert.Equal("read failed", error.Message);
        await Eventually.True(() => stream.Closed);
    }

    [Theory]
    [InlineData("messages")]
    [InlineData("predictions")]
    public async Task A_cancelled_Job_completes_without_an_error_through_either_view_even_when_the_server_ends_it_with_error(string view)
    {
        var rig = new Rig();
        var (pipeline, socket) = await rig.Open();
        var job = pipeline.SetSource(Chunked(() => new TrackedStream(10)));
        var read = Drain(job, view);
        await socket.SentOfType("setSource");

        job.Cancel();
        await socket.SentOfType("stopSource");
        socket.Say(new { type = "end", id = job.Id, reason = "error" });

        await read;
        Assert.True(read.IsCompletedSuccessfully);
    }

    private static Task Drain(Job job, string view) => view == "messages"
        ? Task.Run(async () => { await foreach (var _ in job.Messages()) { } })
        : Task.Run(async () => { await foreach (var _ in job.Predictions()) { } });

    private sealed class CountedStream : MemoryStream
    {
        public readonly ManualResetEventSlim Gate = new();
        public volatile bool Reading;
        public int Disposals;

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
        {
            Reading = true;
            await Task.Run(Gate.Wait);
            throw new IOException("read failed late");
        }

        protected override void Dispose(bool disposing)
        {
            Interlocked.Increment(ref Disposals);
            base.Dispose(disposing);
        }
    }

    [Fact]
    public async Task A_stream_that_fails_after_its_socket_was_replaced_is_closed_once()
    {
        var rig = new Rig();
        var (pipeline, first) = await rig.Open();
        var stream = new CountedStream();
        var job = pipeline.SetSource(Chunked(() => stream));
        var next = job.Messages().GetAsyncEnumerator().MoveNextAsync().AsTask();
        await first.SentOfType("setSource");
        first.Say(new { type = "send", id = job.Id, credit = 100 });
        await Eventually.True(() => stream.Reading);
        first.Close(1001, "going away");
        Assert.True(await next);
        await Eventually.True(() => stream.Disposals == 1);

        stream.Gate.Set();
        await Eventually.Settle();

        Assert.Equal(1, stream.Disposals);
    }

    [Fact]
    public async Task Status_carries_the_Pipeline_id()
    {
        var rig = new Rig();
        var (pipeline, _) = await rig.Open();

        Assert.Equal(pipeline.Id, pipeline.Status().Id);
    }

    [Fact]
    public async Task Two_uploads_started_together_are_each_sent()
    {
        var rig = new Rig();
        var (pipeline, socket) = await rig.Open();
        Source Upload(byte marker) =>
            new(new Media.Upload("image/jpeg", UploadContent.FromStream(() => new MemoryStream(new[] { marker }), 1)));

        pipeline.SetSource(Upload(7));
        pipeline.SetSource(Upload(8));

        await Eventually.True(() => socket.Sent.OfType<BinaryFrame>().Count() == 2);
        var markers = socket.Sent.OfType<BinaryFrame>().Select(f => f.Bytes.Span[^1]).Order();
        Assert.Equal(new byte[] { 7, 8 }, markers);
    }

    [Fact]
    public async Task A_bug_a_replaced_socket_throws_late_does_not_replace_the_new_socket()
    {
        var rig = new Rig();
        rig.Sockets.NextIgnoresToken = true;
        var (pipeline, first) = await rig.Open();
        var job = pipeline.SetSource(LiveUrl);
        var messages = job.Messages().GetAsyncEnumerator();
        var next = messages.MoveNextAsync().AsTask();
        await first.SentOfType("setSource");
        first.FailSends = true;
        pipeline.PingAsync().ContinueWith(_ => { }).Ignore();
        Assert.True(await next);
        await rig.AdvanceUntilConnect();
        var second = await rig.Sockets.Socket(1);
        await Rig.Answer(second, "setPop");
        Assert.IsType<Reconnected>(await Take(messages));
        var pulled = messages.MoveNextAsync().AsTask();

        first.ThrowOnReceive = new InvalidOperationException("a bug in the old transport");
        first.Say(Rig.Prediction(job.Id, 99));
        await Eventually.Settle();
        second.Say(Rig.Prediction(job.Id, 1));

        Assert.True(await pulled.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(1, Assert.IsType<PredictionMessage>(messages.Current).Prediction.Timestamp);
        Assert.Equal(PipelineState.Open, pipeline.Status().State);
        Assert.Equal(2, rig.Sockets.Attempts);
    }
}

internal static class TaskExtensions
{
    public static void Ignore(this Task task) => _ = task;
}
