using EyePop.Core;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using EyePop.Protocol;
using EyePop.Shell;

namespace EyePop.Tests;

/// <summary>The server's end of a socket, driven by the test.</summary>
internal sealed class FakeSocket : ISocket
{
    private readonly Channel<Outcome<Frame>> _inbound = Channel.CreateUnbounded<Outcome<Frame>>();
    private readonly List<Frame> _sent = new();
    private int _received;
    private int _receiveCalls;
    private int _disposed;
    private int _blockedSends;
    private volatile bool _failSends;
    private volatile bool _blockSends;
    private volatile Exception? _throwOnReceive;

    public string? Jwt { get; init; }

    /// <summary>A socket whose receive does not honour cancellation, like one a real transport is still reading from.</summary>
    public bool IgnoreToken { get; init; }

    public bool FailSends { get => _failSends; set => _failSends = value; }
    public bool BlockSends { get => _blockSends; set => _blockSends = value; }
    public Exception? ThrowOnReceive { get => _throwOnReceive; set => _throwOnReceive = value; }

    public int Received => Volatile.Read(ref _received);

    /// <summary>How many receives were started: one more than <see cref="Received"/> while the reader waits for a frame.</summary>
    public int ReceiveCalls => Volatile.Read(ref _receiveCalls);
    /// <summary>How many sends began and are stuck because <see cref="BlockSends"/> is set.</summary>
    public int BlockedSends => Volatile.Read(ref _blockedSends);

    public bool Disposed => Volatile.Read(ref _disposed) == 1;

    public IReadOnlyList<Frame> Sent { get { lock (_sent) return _sent.ToArray(); } }

    public IEnumerable<JsonNode> SentJson =>
        Sent.OfType<TextFrame>().Select(f => JsonNode.Parse(f.Text)!);

    public void Say(string json) => _inbound.Writer.TryWrite(new Outcome<Frame>.Ok(new TextFrame(json)));

    public void Say(object message) => Say(JsonSerializer.Serialize(message));

    public void SayRaw(Frame frame) => _inbound.Writer.TryWrite(new Outcome<Frame>.Ok(frame));

    public void Close(int? code, string? reason) => _inbound.Writer.TryWrite(new Outcome<Frame>.Failed(new Failure.SocketClosed(code, reason)));

    public async Task SendAsync(Frame frame, CancellationToken ct)
    {
        if (Disposed || FailSends) throw new IOException("the socket is closed");
        if (BlockSends)
        {
            Interlocked.Increment(ref _blockedSends);
            await Task.Delay(Timeout.Infinite, ct);
        }
        lock (_sent) _sent.Add(frame);
    }

    public async Task<Outcome<Frame>> ReceiveAsync(CancellationToken ct)
    {
        Interlocked.Increment(ref _receiveCalls);
        if (ThrowOnReceive is { } failure) throw failure;
        var inbound = await _inbound.Reader.ReadAsync(IgnoreToken ? CancellationToken.None : ct);
        Interlocked.Increment(ref _received);
        return inbound;
    }

    public ValueTask DisposeAsync()
    {
        Interlocked.Exchange(ref _disposed, 1);
        // A receive that ignores its token ends when the socket goes, as a transport's would.
        if (!IgnoreToken) _inbound.Writer.TryComplete();
        return default;
    }

    public async Task<JsonNode> SentOfType(string type, int index = 0)
    {
        await Eventually.True(() => SentJson.Count(j => j["type"]?.GetValue<string>() == type) > index);
        return SentJson.Where(j => j["type"]?.GetValue<string>() == type).ElementAt(index);
    }
}
