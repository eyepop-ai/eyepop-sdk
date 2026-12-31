using System.Buffers;
using System.Buffers.Binary;
using System.Collections.Frozen;
using System.Net.WebSockets;
using System.Text.Json;
using System.Threading.Channels;

namespace EyePop;

internal sealed class PipelineSocket
{
    private static readonly TimeSpan HeartbeatInterval = TimeSpan.FromSeconds(20);
    private const int FramesWaitingToBeSent = 4;
    private const int ReceiveBufferBytes = 16 * 1024;
    private const int SentFragmentBytes = 64 * 1024;
    private const byte ChunkOfUpload = 1;
    private const byte CombinedUpload = 2;
    private const int CombinedPrefixBytes = 5;

    // A message of a newer type is skipped, so a server that adds one breaks nobody. A known message that does not read ends the socket.
    private static readonly FrozenSet<string?> KnownMessageTypes = FrozenSet.Create<string?>(
        "result", "send", "credit", "start", "prediction", "dropped", "usage", "status", "warning", "end", "done", "pong", "error");

    private readonly WebSocket webSocket;
    private readonly Channel<OutgoingFrame> unsent = Channel.CreateBounded<OutgoingFrame>(FramesWaitingToBeSent);
    private readonly CancellationTokenSource closeDeadline;
    private readonly ITimer heartbeat;
    private readonly TaskCompletionSource closed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Action refuseCredential;
    private readonly Lock gate = new();
    private readonly Dictionary<string, Asked> askedById = [];
    private EyePopException? failure;
    private bool quitting;
    private bool heardSinceLastBeat = true;
    private bool handingOverAnswer;
    private bool sentSinceLastBeat;

    private PipelineSocket(WebSocket webSocket, Action refuseCredential, TimeProvider timeProvider)
    {
        this.webSocket = webSocket;
        this.refuseCredential = refuseCredential;
        closeDeadline = new CancellationTokenSource(Timeout.InfiniteTimeSpan, timeProvider);
        heartbeat = timeProvider.CreateTimer(_ => CloseWhenSilent(), null, HeartbeatInterval, HeartbeatInterval);
    }

    public Task Closed => closed.Task;

    public static async Task<PipelineSocket> OpenAsync(
        Uri pipelineUrl,
        string token,
        Action refuseCredential,
        TimeSpan timeout,
        Dependencies dependencies,
        CancellationToken cancellationToken)
    {
        var socketUrl = SocketUrl(pipelineUrl);
        string[] subprotocols = ["eyepop.v1", $"eyepop.bearer.{token}"];
        try
        {
            var webSocket = await Retry.TryOnceAsync(
                tryCancellation => dependencies.OpenWebSocket(socketUrl, subprotocols, tryCancellation),
                timeout,
                dependencies.TimeProvider,
                cancellationToken).ConfigureAwait(false);
            var socket = new PipelineSocket(webSocket, refuseCredential, dependencies.TimeProvider);
            _ = socket.RunAsync();
            return socket;
        }
        catch (WebSocketException refusalListingTheToken)
        {
            var causeWithoutTheToken = new WebSocketException(
                refusalListingTheToken.WebSocketErrorCode, refusalListingTheToken.InnerException);
            throw new EyePopException(ErrorCode.ConnectionFailed, innerException: causeWithoutTheToken);
        }
        catch (HttpRequestException refusal)
        {
            throw new EyePopException(ErrorCode.ConnectionFailed, innerException: refusal);
        }
    }

    public async Task AskAsync(
        ICommand command,
        Func<Message, CancellationToken, ValueTask<bool>> receiveAnswer,
        ReadOnlyMemory<byte>? media,
        CancellationToken cancellationToken)
    {
        var askOver = new CancellationTokenSource();
        var asked = new Asked(receiveAnswer, askOver.Token);
        lock (gate)
        {
            if (failure is not null)
                throw failure;
            if (!askedById.TryAdd(command.Id, asked))
                throw new InvalidOperationException($"An ask with the id {command.Id} is already waiting.");
        }
        try
        {
            await SendAsync(command, media, cancellationToken).ConfigureAwait(false);
            await asked.LastAnswer.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            lock (gate)
                askedById.Remove(command.Id);
            await askOver.CancelAsync().ConfigureAwait(false);
            askOver.Dispose();
        }
    }

    public Task SendAsync(ICommand command, ReadOnlyMemory<byte>? media, CancellationToken cancellationToken)
    {
        var frame = media is { } mediaBytes ? CombinedFrame(command, mediaBytes) : CommandFrame(command);
        return QueueAsync(frame, cancellationToken);
    }

    public void SendIfThereIsRoom(ICommand command)
    {
        var frame = CommandFrame(command);
        unsent.Writer.TryWrite(frame);
    }

    public Task SendChunkAsync(ReadOnlyMemory<byte> fileSlice, CancellationToken cancellationToken)
    {
        byte[] chunkBytes = [ChunkOfUpload, .. fileSlice.Span];
        var frame = new OutgoingFrame(chunkBytes, WebSocketMessageType.Binary);
        return QueueAsync(frame, cancellationToken);
    }

    public void Quit()
    {
        var quitFailure = new EyePopException(ErrorCode.ConnectionFailed);
        End(quitFailure, sayQuit: true);
    }

    private async Task QueueAsync(OutgoingFrame frame, CancellationToken cancellationToken)
    {
        try
        {
            await unsent.Writer.WriteAsync(frame, cancellationToken).ConfigureAwait(false);
        }
        catch (ChannelClosedException)
        {
            throw failure!;
        }
    }

    private async Task RunAsync()
    {
        var receiving = ReceiveUntilClosedAsync();
        await SendUntilEndedAsync().ConfigureAwait(false);
        await receiving.ConfigureAwait(false);
        webSocket.Dispose();
        closeDeadline.Dispose();
    }

    private async Task SendUntilEndedAsync()
    {
        try
        {
            await foreach (var frame in unsent.Reader.ReadAllAsync().ConfigureAwait(false))
            {
                if (!FailedWithoutQuitting())
                    await SendFrameAsync(frame).ConfigureAwait(false);
            }
            if (quitting)
            {
                var quit = new Quit { Type = QuitType.Quit, Id = "quit" };
                var quitFrame = CommandFrame(quit);
                await SendFrameAsync(quitFrame).ConfigureAwait(false);
            }
            await webSocket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, closeDeadline.Token).ConfigureAwait(false);
        }
        catch (Exception lost)
        {
            EndAsLost(lost);
        }
    }

    private bool FailedWithoutQuitting()
    {
        lock (gate)
            return failure is not null && !quitting;
    }

    private async Task SendFrameAsync(OutgoingFrame frame)
    {
        var unsentBytes = frame.Bytes;
        while (!unsentBytes.IsEmpty)
        {
            var fragmentLength = Math.Min(unsentBytes.Length, SentFragmentBytes);
            var fragment = unsentBytes[..fragmentLength];
            unsentBytes = unsentBytes[fragmentLength..];
            await webSocket.SendAsync(fragment, frame.Type, unsentBytes.IsEmpty, closeDeadline.Token).ConfigureAwait(false);
            lock (gate)
                sentSinceLastBeat |= !frame.IsHeartbeat;
        }
    }

    private async Task ReceiveUntilClosedAsync()
    {
        var messageBytes = new ArrayBufferWriter<byte>();
        try
        {
            while (true)
            {
                var buffer = messageBytes.GetMemory(ReceiveBufferBytes);
                var received = await webSocket.ReceiveAsync(buffer, closeDeadline.Token).ConfigureAwait(false);
                if (received.MessageType == WebSocketMessageType.Close)
                    break;

                messageBytes.Advance(received.Count);
                if (!received.EndOfMessage)
                    continue;

                await HandleAsync(messageBytes.WrittenMemory, received.MessageType).ConfigureAwait(false);
                messageBytes.ResetWrittenCount();
            }
            var closeReason = webSocket.CloseStatusDescription ?? "";
            var serverClosed = new EyePopException(ErrorCode.ConnectionFailed, closeReason);
            End(serverClosed, closeReason);
        }
        catch (Exception lost)
        {
            EndAsLost(lost);
        }
    }

    private async Task HandleAsync(ReadOnlyMemory<byte> messageBytes, WebSocketMessageType messageType)
    {
        bool alreadyEnded;
        lock (gate)
        {
            heardSinceLastBeat = true;
            alreadyEnded = failure is not null;
        }
        string? id;
        Message? message;
        try
        {
            (id, message) = Read(messageBytes, messageType);
        }
        catch (Exception unreadable)
        {
            var unexpectedAnswer = new EyePopException(ErrorCode.UnexpectedAnswer, innerException: unreadable);
            End(unexpectedAnswer);
            return;
        }

        if (message is not { } known)
            return;

        if (!string.IsNullOrEmpty(id))
        {
            if (!alreadyEnded)
                await DeliverAsync(id, known).ConfigureAwait(false);
        }
        else if (known.Error is { } error)
        {
            var serverError = new EyePopException(error.Error, error.Message);
            End(serverError, error.Error);
        }
    }

    private static (string? Id, Message? Message) Read(ReadOnlyMemory<byte> messageBytes, WebSocketMessageType messageType)
    {
        if (messageType != WebSocketMessageType.Text)
            throw new EyePopException(ErrorCode.UnexpectedAnswer);

        using var document = JsonDocument.Parse(messageBytes);
        var root = document.RootElement;
        _ = root.GetProperty("type").GetString() ?? throw new EyePopException(ErrorCode.UnexpectedAnswer);
        var id = root.TryGetProperty("id", out var idProperty) ? idProperty.GetString() : null;
        return (id, MessageIn(root));
    }

    internal static Message? MessageIn(JsonElement root)
    {
        var type = root.GetProperty("type").GetString();
        if (!KnownMessageTypes.Contains(type))
            return null;
        return root.Deserialize<Message>(Json.Options);
    }

    private async Task DeliverAsync(string id, Message message)
    {
        Asked? asked;
        lock (gate)
            asked = askedById.GetValueOrDefault(id);
        if (asked is null)
            return;

        var answeredFailure = FailureIn(message);
        if (answeredFailure is not null && message.End is null)
        {
            asked.LastAnswer.TrySetException(answeredFailure);
            return;
        }

        bool isLast;
        try
        {
            lock (gate)
                handingOverAnswer = true;
            isLast = await asked.ReceiveAnswer(message, asked.Over).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (asked.Over.IsCancellationRequested)
        {
            return;
        }
        catch (Exception handlerFailure)
        {
            asked.LastAnswer.TrySetException(handlerFailure);
            return;
        }
        finally
        {
            lock (gate)
            {
                handingOverAnswer = false;
                heardSinceLastBeat = true;
            }
        }
        if (answeredFailure is not null)
            asked.LastAnswer.TrySetException(answeredFailure);
        else if (isLast)
            asked.LastAnswer.TrySetResult();
    }

    private void CloseWhenSilent()
    {
        bool silent;
        lock (gate)
        {
            silent = !(heardSinceLastBeat || handingOverAnswer || sentSinceLastBeat);
            heardSinceLastBeat = false;
            sentSinceLastBeat = false;
        }
        if (silent)
        {
            var silence = new EyePopException(ErrorCode.ConnectionFailed);
            End(silence);
            return;
        }
        var ping = new Ping { Type = PingType.Ping, Id = "ping" };
        var pingFrame = CommandFrame(ping) with { IsHeartbeat = true };
        unsent.Writer.TryWrite(pingFrame);
    }

    private void EndAsLost(Exception lost)
    {
        var connectionLost = new EyePopException(ErrorCode.ConnectionFailed, innerException: lost);
        End(connectionLost);
    }

    private void End(EyePopException cause, string closeReason = "", bool sayQuit = false)
    {
        if (closeReason == "credential_expired")
            refuseCredential();
        Asked[] pending;
        lock (gate)
        {
            if (failure is not null)
                return;
            failure = cause;
            quitting = sayQuit;
            pending = [.. askedById.Values];
        }
        heartbeat.Dispose();
        closeDeadline.CancelAfter(HeartbeatInterval);
        unsent.Writer.TryComplete();
        closed.TrySetResult();
        foreach (var asked in pending)
            asked.LastAnswer.TrySetException(cause);
    }

    private static EyePopException? FailureIn(Message message) => message switch
    {
        { Error: { } error } => new EyePopException(error.Error, error.Message),
        { End: { Reason: Reason.Error } end } => new EyePopException(ErrorCode.SourceFailed, end.Message),
        _ => null,
    };

    private static OutgoingFrame CommandFrame(ICommand command)
    {
        var commandJson = JsonSerializer.SerializeToUtf8Bytes(command, command.GetType(), Json.Options);
        return new OutgoingFrame(commandJson, WebSocketMessageType.Text);
    }

    private static OutgoingFrame CombinedFrame(ICommand command, ReadOnlyMemory<byte> media)
    {
        var commandJson = JsonSerializer.SerializeToUtf8Bytes(command, command.GetType(), Json.Options);
        var combinedBytes = new byte[CombinedPrefixBytes + commandJson.Length + media.Length];
        combinedBytes[0] = CombinedUpload;
        var commandLength = combinedBytes.AsSpan(1);
        BinaryPrimitives.WriteUInt32BigEndian(commandLength, (uint)commandJson.Length);
        commandJson.CopyTo(combinedBytes, CombinedPrefixBytes);
        var mediaDestination = combinedBytes.AsMemory(CombinedPrefixBytes + commandJson.Length);
        media.CopyTo(mediaDestination);
        return new OutgoingFrame(combinedBytes, WebSocketMessageType.Binary);
    }

    private static Uri SocketUrl(Uri pipelineUrl)
    {
        var pipelinePath = new Uri(pipelineUrl, "/api/v1/pipeline");
        var socketScheme = pipelinePath.Scheme == Uri.UriSchemeHttp ? Uri.UriSchemeWs : Uri.UriSchemeWss;
        return new UriBuilder(pipelinePath) { Scheme = socketScheme }.Uri;
    }

    private sealed record OutgoingFrame(ReadOnlyMemory<byte> Bytes, WebSocketMessageType Type, bool IsHeartbeat = false);

    private sealed record Asked(Func<Message, CancellationToken, ValueTask<bool>> ReceiveAnswer, CancellationToken Over)
    {
        public TaskCompletionSource LastAnswer { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
}
