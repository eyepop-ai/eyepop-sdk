using System.Buffers;
using System.IO.Pipelines;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using Xunit;

namespace EyePop.Tests;

internal sealed class FakePipeline
{
    private readonly Channel<FakeServerSocket> opened = Channel.CreateUnbounded<FakeServerSocket>();

    public Task<WebSocket> OpenAsync(Uri url, IReadOnlyList<string> subprotocols, CancellationToken cancellationToken)
    {
        var smallSendBuffer = new PipeOptions(pauseWriterThreshold: 16 * 1024, resumeWriterThreshold: 8 * 1024);
        var toServer = new Pipe(smallSendBuffer);
        var toClient = new Pipe();
        var clientStream = new DuplexStream(toClient.Reader.AsStream(), toServer.Writer.AsStream());
        var serverStream = new DuplexStream(toServer.Reader.AsStream(), toClient.Writer.AsStream());
        var client = WebSocket.CreateFromStream(clientStream, new WebSocketCreationOptions { IsServer = false });
        var server = WebSocket.CreateFromStream(serverStream, new WebSocketCreationOptions { IsServer = true });
        opened.Writer.TryWrite(new FakeServerSocket(url, subprotocols, server));
        return Task.FromResult(client);
    }

    public async Task<FakeServerSocket> NextSocketAsync() =>
        await opened.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

    public bool OpenedAnother => opened.Reader.TryPeek(out _);

    private sealed class DuplexStream(Stream input, Stream output) : Stream
    {
        public override bool CanRead => true;
        public override bool CanWrite => true;
        public override bool CanSeek => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            input.ReadAsync(buffer, cancellationToken);

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default) =>
            output.WriteAsync(buffer, cancellationToken);

        public override Task FlushAsync(CancellationToken cancellationToken) => output.FlushAsync(cancellationToken);
        public override void Flush() => output.Flush();
        public override int Read(byte[] buffer, int offset, int count) => input.Read(buffer, offset, count);
        public override void Write(byte[] buffer, int offset, int count) => output.Write(buffer, offset, count);
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            input.Dispose();
            output.Dispose();
        }
    }
}

internal sealed record Frame(WebSocketMessageType Type, byte[] Bytes)
{
    public (string Type, string Id) Command => CommandIn(Bytes);

    public static (string Type, string Id) CommandIn(ReadOnlySpan<byte> commandJson)
    {
        var command = JsonNode.Parse(commandJson)!;
        return ((string)command["type"]!, (string)command["id"]!);
    }
}

internal sealed class FakeServerSocket(Uri url, IReadOnlyList<string> subprotocols, WebSocket webSocket)
{
    public Uri Url => url;

    public IReadOnlyList<string> Subprotocols => subprotocols;

    public async Task<Frame> ReceiveAsync()
    {
        var messageBytes = new ArrayBufferWriter<byte>();
        ValueWebSocketReceiveResult received;
        do
        {
            var buffer = messageBytes.GetMemory(64 * 1024);
            received = await ReceiveIntoAsync(buffer);
            messageBytes.Advance(received.Count);
        }
        while (!received.EndOfMessage);
        return new Frame(received.MessageType, messageBytes.WrittenSpan.ToArray());
    }

    public async Task ReadPartOfAMessageAsync(int byteCount)
    {
        var buffer = new byte[byteCount];
        for (var read = 0; read < byteCount;)
        {
            var unfilled = buffer.AsMemory(read);
            var received = await ReceiveIntoAsync(unfilled);
            read += received.Count;
        }
    }

    private async Task<ValueWebSocketReceiveResult> ReceiveIntoAsync(Memory<byte> buffer)
    {
        using var waiting = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        waiting.CancelAfter(TimeSpan.FromSeconds(10));
        return await webSocket.ReceiveAsync(buffer, waiting.Token);
    }

    public async Task<string> ReceiveCommandAsync()
    {
        var frame = await ReceiveAsync();
        Assert.Equal(WebSocketMessageType.Text, frame.Type);
        return frame.Command.Type;
    }

    public async Task SendAsync(string message)
    {
        var messageBytes = Encoding.UTF8.GetBytes(message);
        await webSocket.SendAsync(messageBytes.AsMemory(), WebSocketMessageType.Text, true, TestContext.Current.CancellationToken);
    }

    public Task CloseAsync(string reason) =>
        webSocket.CloseOutputAsync(WebSocketCloseStatus.PolicyViolation, reason, TestContext.Current.CancellationToken);
}
