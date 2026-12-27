using System.Text;
using Xunit;

namespace EyePop.Tests;

public partial class StreamingTests
{
    private static readonly byte[] VideoBytes = "0123456789"u8.ToArray();

    private static Task GiveCreditAsync(FakeServerSocket server, string type, int bytes)
    {
        var member = type == "send" ? "credit" : "bytes";
        return SendForSourceAsync(server, type, $""","{member}":{bytes}""");
    }

    private static async Task<string> ReceiveChunkAsync(FakeServerSocket server)
    {
        var frame = await server.ReceiveAsync();
        Assert.Equal(1, frame.Bytes[0]);
        return Encoding.UTF8.GetString(frame.Bytes.AsSpan(1));
    }

    private static async Task ReceiveUploadedAsync(FakeServerSocket server)
    {
        var frame = await server.ReceiveAsync();
        Assert.Equal(("uploaded", "source-1"), frame.Command);
    }

    [Fact]
    public void An_upload_asks_for_no_more_than_its_credit_and_says_uploaded_when_the_stream_ends()
    {
        IUploadEvent[] uploadEvents =
        [
            new Send { CreditBytes = 10 }, new ChunkSent(6), new ChunkSent(4), new Credit { Bytes = 3 },
            new StreamEnded(), new Credit { Bytes = 5 },
        ];
        var upload = Upload.New;
        var actions = new List<UploadAction?>();

        foreach (var uploadEvent in uploadEvents)
        {
            var step = Upload.OnUpload(upload, uploadEvent);
            upload = step.Upload;
            actions.Add(step.Action);
        }

        Assert.Equal(
            [new ChunkAction(10), new ChunkAction(4), null, new ChunkAction(3), new UploadedAction(), null],
            actions);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void An_upload_is_over_once_its_source_ends_or_is_stopped(bool ended)
    {
        IUploadEvent over = ended ? new EndMessage { Reason = "eos" } : new Stopped();
        var stopped = Upload.OnUpload(Upload.New, over).Upload;

        var step = Upload.OnUpload(stopped, new Credit { Bytes = 5 });

        Assert.Null(step.Action);
    }

    [Theory]
    [InlineData("clip.MP4", "clip.MP4", "video/mp4")]
    [InlineData("file:///videos/clip.mov", "/videos/clip.mov", "video/quicktime")]
    [InlineData("videos.mp4/clip", "videos.mp4/clip", "video/*")]
    [InlineData("clip.unknown", "clip.unknown", "video/*")]
    public async Task A_path_is_uploaded_with_the_type_of_its_extension(string written, string opened, string contentType)
    {
        var file = new MemoryStream(VideoBytes);
        var openedPaths = new List<string>();
        Stream OpenFile(string path)
        {
            openedPaths.Add(path);
            return file;
        }
        var stream = Client(openFile: OpenFile).RunStreamingAsync("eyepop.person:latest", written, TestCancellation);
        await using var run = stream.GetAsyncEnumerator(TestCancellation);
        var first = NextAsync<RunEnd>(run);
        var server = await pipeline.NextSocketAsync();
        var setSource = await ReceiveSetSourceAsync(server);

        await GiveCreditAsync(server, "send", 4);
        var firstSlice = await ReceiveChunkAsync(server);
        await GiveCreditAsync(server, "credit", 100);
        var secondSlice = await ReceiveChunkAsync(server);
        await ReceiveUploadedAsync(server);
        await SendForSourceAsync(server, "start");
        await SendForSourceAsync(server, "end", ""","reason":"eos" """);
        await first;

        Assert.Equal([opened], openedPaths);
        Assert.Equal(contentType, (string)setSource["upload"]!["contentType"]!);
        Assert.Null(setSource["url"]);
        Assert.Equal(("0123", "456789"), (firstSlice, secondSlice));
        Assert.False(await run.MoveNextAsync());
        Assert.False(file.CanRead);
    }

    [Fact]
    public async Task A_stream_is_uploaded_as_untyped_video_and_left_open()
    {
        var video = new MemoryStream(VideoBytes);
        var media = Media.FromStream(video);
        await using var run = Client().RunStreamingAsync("eyepop.person:latest", media, TestCancellation).GetAsyncEnumerator(TestCancellation);
        var first = NextAsync<RunEnd>(run);
        var server = await pipeline.NextSocketAsync();
        var setSource = await ReceiveSetSourceAsync(server);

        await GiveCreditAsync(server, "send", 100);
        var fileSlice = await ReceiveChunkAsync(server);
        await ReceiveUploadedAsync(server);
        await SendForSourceAsync(server, "start");
        await SendForSourceAsync(server, "end", ""","reason":"eos" """);
        await first;

        Assert.Equal("video/*", (string)setSource["upload"]!["contentType"]!);
        Assert.Equal("0123456789", fileSlice);
        Assert.False(await run.MoveNextAsync());
        Assert.True(video.CanRead);
    }

    [Fact]
    public async Task A_file_that_cannot_be_read_fails_the_run_before_a_socket_opens()
    {
        var media = Media.FromFile("missing.mp4");
        await using var run = Client().RunStreamingAsync("eyepop.person:latest", media, TestCancellation).GetAsyncEnumerator(TestCancellation);

        Assert.Equal(ErrorCode.FileUnreadable, await FailureCodeAsync(run));
        Assert.False(pipeline.OpenedAnother);
    }

    [Fact]
    public async Task A_try_does_not_time_the_upload_but_does_time_the_start_after_it()
    {
        var options = new EyePopOptions { Timeout = TimeSpan.FromSeconds(10) };
        var media = Media.FromStream(new MemoryStream(VideoBytes));
        await using var run = Client(options).RunStreamingAsync("eyepop.person:latest", media, TestCancellation).GetAsyncEnumerator(TestCancellation);
        var failing = FailureCodeAsync(run);
        var server = await pipeline.NextSocketAsync();
        await ReceiveSetSourceAsync(server);
        await GiveCreditAsync(server, "send", 4);
        await ReceiveChunkAsync(server);

        eyePop.Time.Advance(TimeSpan.FromSeconds(15));
        await GiveCreditAsync(server, "credit", 100);
        await ReceiveChunkAsync(server);
        await ReceiveUploadedAsync(server);
        await PassTimeUntilDoneAsync(failing, TimeSpan.FromSeconds(15));

        Assert.Equal(ErrorCode.TimedOut, await failing);
    }

    [Fact]
    public async Task A_stream_that_can_seek_is_sent_again_from_where_it_began()
    {
        var video = new MemoryStream(VideoBytes) { Position = 6 };
        var media = Media.FromStream(video);
        await using var run = Client().RunStreamingAsync("eyepop.person:latest", media, TestCancellation).GetAsyncEnumerator(TestCancellation);
        var first = NextAsync<Status>(run);
        var server = await pipeline.NextSocketAsync();
        await ReceiveSetSourceAsync(server);
        await GiveCreditAsync(server, "send", 100);
        await ReceiveChunkAsync(server);
        await server.CloseAsync("going_away");
        await first;

        var reconnected = await PassTimeUntilAnotherSocketAsync();
        await ReceiveSetSourceAsync(reconnected);
        await GiveCreditAsync(reconnected, "send", 100);

        Assert.Equal("6789", await ReceiveChunkAsync(reconnected));
    }

    [Fact]
    public async Task A_stream_that_cannot_seek_is_not_tried_again_once_sent_from()
    {
        var media = Media.FromStream(new OneWayStream(VideoBytes));
        await using var run = Client().RunStreamingAsync("eyepop.person:latest", media, TestCancellation).GetAsyncEnumerator(TestCancellation);
        var failing = FailureCodeAsync(run);
        var server = await pipeline.NextSocketAsync();
        await ReceiveSetSourceAsync(server);
        await GiveCreditAsync(server, "send", 4);
        await ReceiveChunkAsync(server);

        await server.CloseAsync("going_away");

        Assert.Equal(ErrorCode.ConnectionFailed, await failing);
    }

    [Fact]
    public async Task Cancelling_an_upload_does_not_wait_for_a_read_that_ignores_cancellation()
    {
        using var cancellation = new CancellationTokenSource();
        var video = new StalledStream();
        var media = Media.FromStream(video);
        var stream = Client().RunStreamingAsync("eyepop.person:latest", media, TestCancellation);
        await using var run = stream.GetAsyncEnumerator(cancellation.Token);
        var next = run.MoveNextAsync().AsTask();
        var server = await pipeline.NextSocketAsync();
        await ReceiveSetSourceAsync(server);
        await GiveCreditAsync(server, "send", 4);
        await video.ReadStarted.WaitAsync(RealTimeLimit, TestCancellation);

        await cancellation.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => next.WaitAsync(RealTimeLimit, TestCancellation));
        await AssertStoppedAndQuitAsync(server);
    }

    private sealed class OneWayStream(byte[] bytes) : MemoryStream(bytes)
    {
        public override bool CanSeek => false;
    }

    private sealed class StalledStream : MemoryStream
    {
        private readonly TaskCompletionSource readStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource<int> neverRead = new();

        public Task ReadStarted => readStarted.Task;

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            readStarted.TrySetResult();
            return new ValueTask<int>(neverRead.Task);
        }
    }
}
