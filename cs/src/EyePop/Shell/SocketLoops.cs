using EyePop.Core;

namespace EyePop.Shell;

/// <summary>The two loops that serve one <see cref="Link"/>: they move frames between the socket and the core.</summary>
internal static class SocketLoops
{
    /// <summary>Reads the socket while <paramref name="demand"/> wants it, and reports what arrives.</summary>
    public static async Task Read(Link link, ReadDemand demand, Post post)
    {
        var ct = link.ReadCts.Token;
        try
        {
            while (true)
            {
                await demand.WaitUntilWanted(ct).ConfigureAwait(false);
                post(new Input.Reading(link.Epoch));
                var inbound = await link.Socket.ReceiveAsync(ct).ConfigureAwait(false);
                switch (inbound)
                {
                    case Outcome<Frame>.Failed failed:
                        post(new Input.Failed(link.Epoch, failed.Failure));
                        return;
                    case Outcome<Frame>.Ok message:
                        post(Decode(link.Epoch, message.Value));
                        break;
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            link.Release();
        }
    }

    /// <summary>Sends what the core queued in the link's outbox, and closes the socket when the outbox ends.</summary>
    public static async Task Write(Link link, Post post)
    {
        try
        {
            await foreach (var frame in link.Outbox.Reader.ReadAllAsync(link.WriteCts.Token).ConfigureAwait(false))
            {
                await link.Socket.SendAsync(frame, link.WriteCts.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (IOException)
        {
            post(new Input.Failed(link.Epoch, new Failure.SocketClosed(null, null)));
        }
        finally
        {
            await link.Socket.DisposeAsync().ConfigureAwait(false);
            link.Release();
        }
    }

    private static Input Decode(int epoch, Frame frame) => FrameCodec.Decode(frame) switch
    {
        Decoded.Ok ok => new Input.Received(epoch, ok.Message),
        Decoded.Malformed malformed => new Input.Malformed(epoch, malformed.Reason),
        _ => throw new InvalidOperationException("Decoded is a closed hierarchy"),
    };
}
