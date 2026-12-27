using System.Net.WebSockets;
using System.Text;
using Xunit;

namespace EyePop.Tests;

public class ConnectionTests
{
    private static readonly TimeSpan Beat = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan RealTimeLimit = TimeSpan.FromSeconds(10);

    private readonly FakeEyePop eyePop = new();
    private readonly FakePipeline pipeline = new();
    private readonly Connection connection;

    public ConnectionTests()
    {
        var dependencies = eyePop.Dependencies() with { OpenWebSocket = pipeline.OpenAsync };
        var settings = Settings.From(new EyePopOptions(), dependencies.ReadEnvironment);
        var tokenStore = new TokenStore(settings, dependencies.HttpClient, dependencies.TimeProvider);
        connection = new Connection(settings, dependencies, tokenStore, "eyepop.person");
    }

    private static CancellationToken TestCancellation => TestContext.Current.CancellationToken;

    private async Task<(PipelineSocket Socket, FakeServerSocket Server)> ConnectAsync()
    {
        var opening = connection.SocketAsync(TestCancellation);
        var server = await pipeline.NextSocketAsync();
        await server.ReceiveAsync();
        await server.SendAsync("""{"type":"result","id":"pop"}""");
        return (await opening.WaitAsync(RealTimeLimit, TestCancellation), server);
    }

    private static async Task<Task> AskAsync(
        PipelineSocket socket, FakeServerSocket server, string id, Func<Message, CancellationToken, ValueTask<bool>>? receiveAnswer = null)
    {
        var stopSource = new StopSource { Id = id };
        var asked = socket.AskAsync(stopSource, receiveAnswer ?? LastAtOnce, media: null, TestCancellation);
        await server.ReceiveAsync();
        return asked;
    }

    private static ValueTask<bool> LastAtOnce(Message message, CancellationToken askOver) => ValueTask.FromResult(true);

    private static async Task<string> FailureCodeAsync(Task failing)
    {
        var failure = await Assert.ThrowsAsync<EyePopException>(() => failing.WaitAsync(RealTimeLimit, TestCancellation));
        return failure.Code;
    }

    [Fact]
    public async Task Concurrent_callers_share_one_socket_that_is_usable_after_setPop_is_answered()
    {
        var first = connection.SocketAsync(TestCancellation);
        var second = connection.SocketAsync(TestCancellation);
        var server = await pipeline.NextSocketAsync();
        var firstFrame = await server.ReceiveAsync();
        var usableBeforeTheResult = first.IsCompleted;
        await server.SendAsync("""{"type":"result","id":"pop"}""");

        Assert.False(pipeline.OpenedAnother);
        Assert.False(usableBeforeTheResult);
        Assert.Same(await first.WaitAsync(RealTimeLimit, TestCancellation), await second.WaitAsync(RealTimeLimit, TestCancellation));
        Assert.StartsWith("""{"type":"setPop","id":"pop","pop":""", firstFrame.Text);
        Assert.Equal("wss://pipeline.eyepop.ai/api/v1/pipeline", server.Url.ToString());
        Assert.Equal(["eyepop.v1", "eyepop.bearer.token-1"], server.Subprotocols);
    }

    [Fact]
    public async Task A_refused_setPop_fails_with_its_code_and_quits()
    {
        var opening = connection.SocketAsync(TestCancellation);
        var server = await pipeline.NextSocketAsync();
        await server.ReceiveAsync();
        await server.SendAsync("""{"type":"error","id":"pop","error":"invalid_pop","message":""}""");

        Assert.Equal(ErrorCode.InvalidPop, await FailureCodeAsync(opening));
        Assert.Equal("quit", await server.ReceiveCommandAsync());
    }

    [Fact]
    public async Task Closing_quits_before_the_close_fails_what_is_pending_and_the_next_use_opens_again()
    {
        var (socket, server) = await ConnectAsync();
        var asked = await AskAsync(socket, server, "source");

        await connection.CloseAsync();
        var quit = await server.ReceiveAsync();
        var close = await server.ReceiveAsync();

        Assert.Equal("""{"type":"quit","id":"quit"}""", quit.Text);
        Assert.Equal(WebSocketMessageType.Close, close.Type);
        Assert.Equal(ErrorCode.ConnectionFailed, await FailureCodeAsync(asked));
        Assert.NotSame(socket, (await ConnectAsync()).Socket);
    }

    [Fact]
    public async Task A_ping_goes_out_every_20_seconds_until_nothing_is_heard()
    {
        var (socket, server) = await ConnectAsync();
        var silent = await AskAsync(socket, server, "silent");
        var failed = await AskAsync(socket, server, "failed");

        eyePop.Time.Advance(Beat);
        Assert.Equal("ping", await server.ReceiveCommandAsync());
        await server.SendAsync("""{"type":"end","id":"failed","reason":"error"}""");
        await FailureCodeAsync(failed);
        eyePop.Time.Advance(Beat);
        Assert.Equal("ping", await server.ReceiveCommandAsync());
        eyePop.Time.Advance(Beat);

        Assert.Equal(ErrorCode.ConnectionFailed, await FailureCodeAsync(silent));
    }

    [Fact]
    public async Task A_message_waiting_for_a_slow_reader_is_not_silence()
    {
        var (socket, server) = await ConnectAsync();
        var reading = new TaskCompletionSource();
        var reader = new TaskCompletionSource<bool>();
        var asked = await AskAsync(socket, server, "source", async (_, _) =>
        {
            reading.SetResult();
            return await reader.Task;
        });
        await server.SendAsync("""{"type":"status","id":"source","state":"running"}""");
        await reading.Task.WaitAsync(RealTimeLimit, TestCancellation);

        for (var beat = 0; beat < 3; beat++)
        {
            eyePop.Time.Advance(Beat);
            Assert.Equal("ping", await server.ReceiveCommandAsync());
        }
        reader.SetResult(true);
        await asked.WaitAsync(RealTimeLimit, TestCancellation);
        eyePop.Time.Advance(Beat);

        Assert.Equal("ping", await server.ReceiveCommandAsync());
    }

    [Fact]
    public async Task A_long_send_is_not_silence_only_while_its_bytes_keep_leaving()
    {
        const int fragmentBytes = 64 * 1024;
        var (socket, server) = await ConnectAsync();
        var upload = new Uploaded { Id = "upload" };
        var media = new byte[5 * fragmentBytes];
        var asked = socket.AskAsync(upload, LastAtOnce, media, TestCancellation);
        await server.ReadPartOfAMessageAsync(fragmentBytes / 2);
        eyePop.Time.Advance(Beat);

        for (var beat = 0; beat < 2; beat++)
        {
            await server.ReadPartOfAMessageAsync(fragmentBytes);
            eyePop.Time.Advance(Beat);
            Assert.False(socket.Closed.IsCompleted);
        }
        eyePop.Time.Advance(Beat);

        Assert.Equal(ErrorCode.ConnectionFailed, await FailureCodeAsync(asked));
    }

    [Fact]
    public async Task A_cancelled_ask_stops_holding_back_the_messages_after_its_own()
    {
        var (socket, server) = await ConnectAsync();
        var reading = new TaskCompletionSource();
        using var cancellation = new CancellationTokenSource();
        var slowSource = new StopSource { Id = "slow" };
        var slow = socket.AskAsync(slowSource, async (_, askOver) =>
        {
            reading.SetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, askOver);
            return true;
        }, media: null, cancellation.Token);
        await server.ReceiveAsync();
        var next = await AskAsync(socket, server, "next");
        await server.SendAsync("""{"type":"status","id":"slow","state":"running"}""");
        await reading.Task.WaitAsync(RealTimeLimit, TestCancellation);

        await server.SendAsync("""{"type":"done","id":"next"}""");
        await cancellation.CancelAsync();

        await next.WaitAsync(RealTimeLimit, TestCancellation);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => slow);
    }

    [Theory]
    [InlineData("<html>")]
    [InlineData("""{"id":"first"}""")]
    public async Task A_message_that_cannot_be_read_fails_every_pending_ask(string message)
    {
        var (socket, server) = await ConnectAsync();
        var first = await AskAsync(socket, server, "first");
        var second = await AskAsync(socket, server, "second");

        await server.SendAsync(message);

        Assert.Equal(ErrorCode.UnexpectedAnswer, await FailureCodeAsync(first));
        Assert.Equal(ErrorCode.UnexpectedAnswer, await FailureCodeAsync(second));
    }

    [Fact]
    public async Task A_failed_source_fails_its_ask_and_an_error_without_an_id_fails_the_rest()
    {
        var (socket, server) = await ConnectAsync();
        var first = await AskAsync(socket, server, "first");
        var second = await AskAsync(socket, server, "second");

        await server.SendAsync("""{"type":"end","id":"first","reason":"error"}""");
        var firstCode = await FailureCodeAsync(first);
        await server.SendAsync("""{"type":"error","error":"overloaded","message":""}""");

        Assert.Equal(ErrorCode.SourceFailed, firstCode);
        Assert.Equal(ErrorCode.Overloaded, await FailureCodeAsync(second));
    }

    [Fact]
    public async Task A_socket_closed_because_the_credential_expired_is_not_opened_with_that_token_again()
    {
        var (socket, server) = await ConnectAsync();

        await server.CloseAsync("credential_expired");
        await socket.Closed.WaitAsync(RealTimeLimit, TestCancellation);
        var (_, reopened) = await ConnectAsync();

        Assert.Equal("eyepop.bearer.token-2", reopened.Subprotocols[1]);
    }

    [Fact]
    public async Task Media_goes_out_as_a_combined_frame_and_as_chunks()
    {
        var (socket, server) = await ConnectAsync();
        var uploaded = new Uploaded { Id = "a" };

        await socket.SendAsync(uploaded, new byte[] { 7, 8 }, TestCancellation);
        var fileSlice = new byte[100_000];
        fileSlice[^1] = 9;
        var chunkSent = socket.SendChunkAsync(fileSlice, TestCancellation);
        var combined = await server.ReceiveAsync();
        var chunk = await server.ReceiveAsync();
        await chunkSent;

        var commandJson = Encoding.UTF8.GetBytes("""{"type":"uploaded","id":"a"}""");
        Assert.Equal(WebSocketMessageType.Binary, combined.Type);
        Assert.Equal([2, 0, 0, 0, (byte)commandJson.Length, .. commandJson, 7, 8], combined.Bytes);
        Assert.Equal(WebSocketMessageType.Binary, chunk.Type);
        Assert.Equal([1, .. fileSlice], chunk.Bytes);
    }
}
