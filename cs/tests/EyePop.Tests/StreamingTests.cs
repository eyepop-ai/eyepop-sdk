using System.Text;
using System.Text.Json.Nodes;
using Xunit;

namespace EyePop.Tests;

public partial class StreamingTests
{
    private const string Camera = "rtsp://front-door";
    private const string Video = "https://example.com/clip.mp4";
    private static readonly TimeSpan RealTimeLimit = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan LongestFirstRetryWait = TimeSpan.FromSeconds(1);

    private readonly FakeEyePop eyePop = new();
    private readonly FakePipeline pipeline = new();

    private static CancellationToken TestCancellation => TestContext.Current.CancellationToken;

    private EyePopClient Client(EyePopOptions? options = null, Func<string, Stream>? openFile = null)
    {
        var dependencies = eyePop.Dependencies() with
        {
            OpenWebSocket = pipeline.OpenAsync,
            OpenFile = openFile ?? (path => throw new FileNotFoundException(path)),
        };
        return new EyePopClient(options, dependencies);
    }

    private async Task<FakeServerSocket> PassTimeUntilAnotherSocketAsync()
    {
        var opening = pipeline.NextSocketAsync();
        await PassTimeUntilDoneAsync(opening, LongestFirstRetryWait);
        return await opening.WaitAsync(RealTimeLimit, TestCancellation);
    }

    private async Task PassTimeUntilDoneAsync(Task awaited, TimeSpan atMost)
    {
        var step = TimeSpan.FromMilliseconds(10);
        for (var passed = TimeSpan.Zero; passed < atMost && !awaited.IsCompleted; passed += step)
        {
            eyePop.Time.Advance(step);
            await Task.Delay(TimeSpan.FromMilliseconds(1), TestCancellation);
        }
    }

    private static async Task<JsonNode> ReceiveSetSourceAsync(FakeServerSocket server)
    {
        Assert.Equal("setPop", await server.ReceiveCommandAsync());
        await server.SendAsync("""{"type":"result","id":"pop"}""");
        var frame = await server.ReceiveAsync();
        Assert.Equal(("setSource", "source-1"), frame.Command);
        return JsonNode.Parse(Encoding.UTF8.GetString(frame.Bytes))!;
    }

    private static Task SendForSourceAsync(FakeServerSocket server, string type, string members = "") =>
        server.SendAsync($$"""{"type":"{{type}}","id":"source-1"{{members}}}""");

    private static async Task<T> NextAsync<T>(IAsyncEnumerator<RunEvent> run) where T : RunEvent
    {
        Assert.True(await run.MoveNextAsync().AsTask().WaitAsync(RealTimeLimit, TestCancellation));
        return Assert.IsType<T>(run.Current);
    }

    private static async Task<string> FailureCodeAsync(IAsyncEnumerator<RunEvent> run)
    {
        var failure = await Assert.ThrowsAsync<EyePopException>(
            () => run.MoveNextAsync().AsTask().WaitAsync(RealTimeLimit, TestCancellation));
        return failure.Code;
    }

    private static async Task AssertStoppedAndQuitAsync(FakeServerSocket server)
    {
        var stopSource = await server.ReceiveAsync();
        Assert.Equal(("stopSource", "source-1"), stopSource.Command);
        Assert.Equal("quit", await server.ReceiveCommandAsync());
    }

    [Fact]
    public async Task A_run_gives_results_and_statuses_in_order_and_then_its_end()
    {
        var media = Media.FromUrl(Video) with { Fps = "1/2" };
        var stream = Client().RunStreamingAsync("eyepop.person:latest", media, TestCancellation);
        var openedBeforeTheLoop = pipeline.OpenedAnother;
        await using var run = stream.GetAsyncEnumerator(TestCancellation);

        var first = NextAsync<Status>(run);
        var server = await pipeline.NextSocketAsync();
        var setSource = await ReceiveSetSourceAsync(server);
        await SendForSourceAsync(server, "status", ""","state":"warming","ability":"eyepop.person:latest" """);
        await SendForSourceAsync(server, "start");
        await SendForSourceAsync(server, "usage", ""","milliComputeUnits":500""");
        await SendForSourceAsync(server, "prediction", ""","prediction":{"seconds":1}""");
        await SendForSourceAsync(server, "warning", ""","message":"slow output" """);
        await SendForSourceAsync(server, "dropped", ""","count":3""");
        await SendForSourceAsync(server, "usage", ""","milliComputeUnits":1500""");
        await SendForSourceAsync(server, "prediction", ""","prediction":{"seconds":2}""");
        await SendForSourceAsync(server, "end", ""","reason":"eos","milliComputeUnits":2000""");

        var warming = await first;
        var firstResult = await NextAsync<Result>(run);
        var warning = await NextAsync<Status>(run);
        var dropped = await NextAsync<Status>(run);
        var secondResult = await NextAsync<Result>(run);
        var runEnd = await NextAsync<RunEnd>(run);

        Assert.False(openedBeforeTheLoop);
        Assert.Equal((Video, "1/2"), ((string)setSource["url"]!, (string)setSource["fps"]!));
        Assert.Equal((StatusState.Warming, "eyepop.person:latest"), (warming.State, warming.Ability));
        Assert.Same(media, firstResult.Source);
        Assert.Equal((1, 0.5), (Assert.Single(firstResult.Predictions).Seconds, firstResult.ComputeUnits));
        Assert.Empty(firstResult.Predictions[0].Objects!);
        Assert.Equal((StatusState.Warning, "slow output"), (warning.State, warning.Message));
        Assert.Equal((StatusState.Dropped, 3L), (dropped.State, dropped.Count));
        Assert.Equal((2, 1.5), (Assert.Single(secondResult.Predictions).Seconds, secondResult.ComputeUnits));
        Assert.Equal((RunEndReason.Eos, 2.0), (runEnd.Reason, runEnd.ComputeUnits));
        Assert.False(await run.MoveNextAsync());
    }

    [Fact]
    public void A_preempted_source_ends_the_run_as_preempted()
    {
        var preempted = new EndMessage { Type = EndMessageType.End, Id = "source", Reason = Reason.Preempted, MilliComputeUnits = 250 };

        var step = Playback.OnMessage(Playback.New, preempted, Camera);

        var runEnd = Playback.EndOf(step.Playback);
        Assert.Equal((RunEndReason.Preempted, 0.25), (runEnd.Reason, runEnd.ComputeUnits));
    }

    [Fact]
    public async Task A_camera_failure_fails_even_a_livestream()
    {
        await using var run = Client().RunStreamingAsync("eyepop.person:latest", Camera, TestCancellation).GetAsyncEnumerator(TestCancellation);
        var failing = FailureCodeAsync(run);
        var server = await pipeline.NextSocketAsync();
        await ReceiveSetSourceAsync(server);

        await SendForSourceAsync(server, "end", ""","reason":"error" """);

        Assert.Equal(ErrorCode.SourceFailed, await failing);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Cancelling_stops_the_source_quits_and_throws(bool afterStart)
    {
        using var cancellation = new CancellationTokenSource();
        var stream = Client().RunStreamingAsync("eyepop.person:latest", Camera, TestCancellation);
        await using var run = stream.GetAsyncEnumerator(cancellation.Token);
        var next = run.MoveNextAsync().AsTask();
        var server = await pipeline.NextSocketAsync();
        await ReceiveSetSourceAsync(server);
        if (afterStart)
        {
            await SendForSourceAsync(server, "start");
            await SendForSourceAsync(server, "prediction", ""","prediction":{}""");
            await next.WaitAsync(RealTimeLimit, TestCancellation);
            next = run.MoveNextAsync().AsTask();
        }

        await cancellation.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => next.WaitAsync(RealTimeLimit, TestCancellation));
        await AssertStoppedAndQuitAsync(server);
    }

    [Fact]
    public async Task Leaving_the_loop_stops_the_source_and_quits_without_throwing()
    {
        var stream = Client().RunStreamingAsync("eyepop.person:latest", Camera, TestCancellation);
        var run = stream.GetAsyncEnumerator(TestCancellation);
        var first = NextAsync<Result>(run);
        var server = await pipeline.NextSocketAsync();
        await ReceiveSetSourceAsync(server);
        await SendForSourceAsync(server, "start");
        await SendForSourceAsync(server, "prediction", ""","prediction":{}""");
        await first;

        await run.DisposeAsync().AsTask().WaitAsync(RealTimeLimit, TestCancellation);

        await AssertStoppedAndQuitAsync(server);
    }

    [Fact]
    public async Task A_dropped_livestream_connects_again_and_keeps_counting_compute_units()
    {
        await using var run = Client().RunStreamingAsync("eyepop.person:latest", Camera, TestCancellation).GetAsyncEnumerator(TestCancellation);
        var first = NextAsync<Result>(run);
        var server = await pipeline.NextSocketAsync();
        await ReceiveSetSourceAsync(server);
        await SendForSourceAsync(server, "start");
        await SendForSourceAsync(server, "usage", ""","milliComputeUnits":1000""");
        await SendForSourceAsync(server, "prediction", ""","prediction":{}""");
        await first;

        await server.CloseAsync("going_away");
        var retrying = await NextAsync<Status>(run);
        var reconnected = await PassTimeUntilAnotherSocketAsync();
        var setSource = await ReceiveSetSourceAsync(reconnected);
        await SendForSourceAsync(reconnected, "start");
        await SendForSourceAsync(reconnected, "usage", ""","milliComputeUnits":500""");
        await SendForSourceAsync(reconnected, "prediction", ""","prediction":{}""");
        var second = await NextAsync<Result>(run);

        Assert.Equal((StatusState.Retrying, ErrorCode.ConnectionFailed), (retrying.State, retrying.Error!.Code));
        Assert.NotNull(retrying.RetryIn);
        Assert.Equal(Camera, (string)setSource["url"]!);
        Assert.Equal(1.5, second.ComputeUnits);
    }

    [Fact]
    public async Task A_livestream_that_records_gives_its_media_id_and_a_new_one_after_it_reconnects()
    {
        var recorded = Media.FromUrl(Camera) with { MediaCacheSeconds = 60 };
        await using var run = Client().RunStreamingAsync("eyepop.person:latest", recorded, TestCancellation).GetAsyncEnumerator(TestCancellation);
        var first = NextAsync<Status>(run);
        var server = await pipeline.NextSocketAsync();
        await ReceiveSetSourceAsync(server);
        await SendForSourceAsync(server, "start", ""","mediaId":"first" """);
        await SendForSourceAsync(server, "prediction", ""","prediction":{}""");
        var firstRecording = await first;
        var firstResult = await NextAsync<Result>(run);

        await server.CloseAsync("going_away");
        await NextAsync<Status>(run);
        var reconnected = await PassTimeUntilAnotherSocketAsync();
        await ReceiveSetSourceAsync(reconnected);
        await SendForSourceAsync(reconnected, "start", ""","mediaId":"second" """);
        await SendForSourceAsync(reconnected, "prediction", ""","prediction":{}""");
        var secondRecording = await NextAsync<Status>(run);
        var secondResult = await NextAsync<Result>(run);

        Assert.Equal((StatusState.Recording, "first", "first"), (firstRecording.State, firstRecording.MediaId, firstResult.MediaId));
        Assert.Equal((StatusState.Recording, "second", "second"), (secondRecording.State, secondRecording.MediaId, secondResult.MediaId));
    }

    [Fact]
    public async Task The_end_of_a_livestream_has_the_frames_skipped_on_every_connection()
    {
        await using var run = Client().RunStreamingAsync("eyepop.person:latest", Camera, TestCancellation).GetAsyncEnumerator(TestCancellation);
        var first = NextAsync<Status>(run);
        var server = await pipeline.NextSocketAsync();
        await ReceiveSetSourceAsync(server);
        await SendForSourceAsync(server, "start");
        await SendForSourceAsync(server, "warning", ""","info":{"code":"frames_dropped","dropped":3,"total":3}""");
        await SendForSourceAsync(server, "warning", ""","info":{"code":"frames_dropped","dropped":1,"total":4}""");
        await first;
        await NextAsync<Status>(run);

        await server.CloseAsync("going_away");
        await NextAsync<Status>(run);
        var reconnected = await PassTimeUntilAnotherSocketAsync();
        await ReceiveSetSourceAsync(reconnected);
        await SendForSourceAsync(reconnected, "start");
        await SendForSourceAsync(reconnected, "end", ""","reason":"eos","droppedFrames":2""");
        var runEnd = await NextAsync<RunEnd>(run);

        Assert.Equal(6, runEnd.DroppedFrames);
    }

    [Fact]
    public async Task A_livestream_that_does_not_start_in_one_try_is_stopped_and_tried_again_past_the_timeout()
    {
        var options = new EyePopOptions { Timeout = TimeSpan.FromSeconds(10) };
        await using var run = Client(options).RunStreamingAsync("eyepop.person:latest", Camera, TestCancellation).GetAsyncEnumerator(TestCancellation);
        var first = NextAsync<Status>(run);
        var server = await pipeline.NextSocketAsync();
        await ReceiveSetSourceAsync(server);

        eyePop.Time.Advance(TimeSpan.FromSeconds(10));
        var retrying = await first;

        Assert.Equal(ErrorCode.TimedOut, retrying.Error!.Code);
        await AssertStoppedAndQuitAsync(server);
    }

    [Fact]
    public async Task A_slow_reader_cannot_push_the_next_try_past_the_timeout()
    {
        var timeout = TimeSpan.FromSeconds(10);
        var tries = 0;
        Func<CancellationToken, Task<bool>> failingTry = _ =>
        {
            tries++;
            return Task.FromException<bool>(new EyePopException(ErrorCode.ConnectionFailed));
        };
        Func<Status, CancellationToken, ValueTask> slowReader = (_, _) =>
        {
            eyePop.Time.Advance(timeout + TimeSpan.FromSeconds(1));
            return ValueTask.CompletedTask;
        };

        var retrying = Retry.RunAsync(failingTry, timeout, eyePop.Dependencies(), slowReader, TestCancellation);

        var failure = await Assert.ThrowsAsync<EyePopException>(() => retrying.WaitAsync(RealTimeLimit, TestCancellation));
        Assert.Equal((ErrorCode.ConnectionFailed, 1), (failure.Code, tries));
    }

    [Fact]
    public async Task A_video_dropped_before_it_starts_is_tried_again()
    {
        await using var run = Client().RunStreamingAsync("eyepop.person:latest", Video, TestCancellation).GetAsyncEnumerator(TestCancellation);
        var first = NextAsync<Status>(run);
        var server = await pipeline.NextSocketAsync();
        await ReceiveSetSourceAsync(server);

        await server.CloseAsync("going_away");

        Assert.Equal(StatusState.Retrying, (await first).State);
    }

    [Fact]
    public async Task A_started_video_fails_when_its_connection_drops()
    {
        await using var run = Client().RunStreamingAsync("eyepop.person:latest", Video, TestCancellation).GetAsyncEnumerator(TestCancellation);
        var first = NextAsync<Result>(run);
        var server = await pipeline.NextSocketAsync();
        await ReceiveSetSourceAsync(server);
        await SendForSourceAsync(server, "start");
        await SendForSourceAsync(server, "prediction", ""","prediction":{}""");
        await first;

        await server.CloseAsync("going_away");

        Assert.Equal(ErrorCode.ConnectionFailed, await FailureCodeAsync(run));
    }

    [Theory]
    [InlineData("rtsp://front-door", null, true)]
    [InlineData("RTMPS://front-door", null, true)]
    [InlineData("https://example.com/live", true, true)]
    [InlineData("https://example.com/clip.mp4", null, false)]
    [InlineData("rtsp://front-door", false, false)]
    public void A_livestream_is_told_by_its_scheme_or_the_live_option(string address, bool? live, bool livestream)
    {
        var media = Media.FromUrl(address) with { Live = live };

        Assert.Equal(livestream, SourceAddress.IsLivestream(media));
    }

    [Fact]
    public async Task A_stream_can_be_looped_only_once()
    {
        var stream = Client().RunStreamingAsync("eyepop.person:latest", "clip.mp4", TestCancellation);
        await using var first = stream.GetAsyncEnumerator(TestCancellation);
        await FailureCodeAsync(first);
        await using var second = stream.GetAsyncEnumerator(TestCancellation);

        await Assert.ThrowsAsync<InvalidOperationException>(() => second.MoveNextAsync().AsTask());
    }
}
