using System.Net.WebSockets;
using System.Text;
using EyePop.Core;

namespace EyePop.Shell;

/// <summary>Opens the pipeline socket with subprotocol eyepop.v1 and the token in the Authorization header.</summary>
internal sealed class ClientWebSocketFactory(TimeProvider time, int maxMessageBytes = ClientWebSocketFactory.DefaultMaxMessageBytes) : ISocketFactory
{
    internal const int DefaultMaxMessageBytes = 64 * 1024 * 1024;

    // The server closes a socket silent for 40 s, so the client socket answers its pings (and sends its own) every 20 s.
    private static readonly TimeSpan KeepAlive = TimeSpan.FromSeconds(20);

    public async Task<Outcome<ISocket>> ConnectAsync(Uri pipelineUrl, string? jwt, CancellationToken ct)
    {
        var socket = new ClientWebSocket();
        socket.Options.AddSubProtocol("eyepop.v1");
        socket.Options.KeepAliveInterval = KeepAlive;
        socket.Options.CollectHttpResponseDetails = true;
        if (jwt is not null)
        {
            socket.Options.SetRequestHeader("Authorization", $"Bearer {jwt}");
        }
        try
        {
            await socket.ConnectAsync(Endpoint(pipelineUrl), ct).ConfigureAwait(false);
            return new Outcome<ISocket>.Ok(new ClientWebSocketAdapter(socket, maxMessageBytes));
        }
        catch (Exception e) when (e is WebSocketException or HttpRequestException or IOException)
        {
            var status = (int)socket.HttpStatusCode is >= 100 and not 101 ? (int?)socket.HttpStatusCode : null;
            var after = socket.HttpResponseHeaders is { } headers && headers.TryGetValue("Retry-After", out var values)
                ? RetryAfter.Parse(values.FirstOrDefault(), time.GetUtcNow())
                : null;
            socket.Dispose();
            return new Outcome<ISocket>.Failed(new Failure.Upgrade(status, after));
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    internal static Uri Endpoint(Uri pipelineUrl)
    {
        var builder = new UriBuilder(pipelineUrl) { Scheme = pipelineUrl.Scheme == Uri.UriSchemeHttps ? "wss" : "ws" };
        builder.Path = builder.Path.TrimEnd('/') + "/api/v1/pipeline";
        return builder.Uri;
    }
}

internal sealed class ClientWebSocketAdapter(ClientWebSocket socket, int maxMessageBytes) : ISocket
{
    private const int ReadBufferBytes = 16 * 1024;
    private static readonly TimeSpan CloseTimeout = TimeSpan.FromSeconds(5);

    // One read loop per socket calls ReceiveAsync, never concurrently, so the buffer is shared by its calls.
    private readonly byte[] _buffer = new byte[ReadBufferBytes];

    public async Task SendAsync(Frame frame, CancellationToken ct)
    {
        try
        {
            var (bytes, type) = frame switch
            {
                TextFrame text => (new ReadOnlyMemory<byte>(Encoding.UTF8.GetBytes(text.Text)), WebSocketMessageType.Text),
                BinaryFrame binary => (binary.Bytes, WebSocketMessageType.Binary),
                _ => throw new InvalidOperationException("Frame is a closed hierarchy"),
            };
            await socket.SendAsync(bytes, type, true, ct).ConfigureAwait(false);
        }
        catch (Exception e) when (e is WebSocketException or ObjectDisposedException or InvalidOperationException)
        {
            throw new IOException("the socket is closed", e);
        }
    }

    public async Task<Outcome<Frame>> ReceiveAsync(CancellationToken ct)
    {
        var message = new MemoryStream();
        try
        {
            while (true)
            {
                var result = await socket.ReceiveAsync(_buffer, ct).ConfigureAwait(false);
                if (result.MessageType == WebSocketMessageType.Close)
                {
                    return new Outcome<Frame>.Failed(new Failure.SocketClosed((int?)result.CloseStatus, result.CloseStatusDescription));
                }
                if (message.Length + result.Count > maxMessageBytes)
                {
                    await CloseTooBig().ConfigureAwait(false);
                    return new Outcome<Frame>.Failed(new Failure.SocketClosed((int)WebSocketCloseStatus.MessageTooBig, "message_too_big"));
                }
                message.Write(_buffer, 0, result.Count);
                if (result.EndOfMessage)
                {
                    return new Outcome<Frame>.Ok(result.MessageType == WebSocketMessageType.Text
                        ? new TextFrame(Encoding.UTF8.GetString(message.GetBuffer(), 0, (int)message.Length))
                        : new BinaryFrame(message.ToArray()));
                }
            }
        }
        catch (Exception e) when (e is WebSocketException or ObjectDisposedException or IOException)
        {
            return new Outcome<Frame>.Failed(new Failure.SocketClosed(null, null));
        }
    }

    private async Task CloseTooBig()
    {
        using var timeout = new CancellationTokenSource(CloseTimeout);
        try
        {
            await socket.CloseOutputAsync(WebSocketCloseStatus.MessageTooBig, "message_too_big", timeout.Token).ConfigureAwait(false);
        }
        catch (Exception e) when (e is WebSocketException or OperationCanceledException or ObjectDisposedException)
        {
        }
    }

    public async ValueTask DisposeAsync()
    {
        // After the server's close the handshake is finished by answering it.
        if (socket.State is WebSocketState.Open or WebSocketState.CloseReceived)
        {
            using var timeout = new CancellationTokenSource(CloseTimeout);
            try
            {
                await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, timeout.Token).ConfigureAwait(false);
            }
            catch (Exception e) when (e is WebSocketException or OperationCanceledException or ObjectDisposedException)
            {
            }
        }
        socket.Dispose();
    }
}
