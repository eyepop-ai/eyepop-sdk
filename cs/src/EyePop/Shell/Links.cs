using EyePop.Core;

namespace EyePop.Shell;

/// <summary>The active <see cref="Link"/> and the sockets waiting for the core to accept them. Thread-safe.</summary>
internal sealed class Links(Dependencies deps, BackgroundTasks tasks, ReadDemand demand, Post post)
{
    private readonly object _gate = new();
    private readonly Dictionary<int, Link> _offered = new();
    private Link? _active;

    /// <summary>Offers the link to the core, which accepts with <see cref="Output.Accept"/> in the same step. Whoever owns the socket closes it: the loops once accepted, otherwise this method, so CloseAsync returns only after a late or rejected socket is closed.</summary>
    public async Task Attach(Link link)
    {
        lock (_gate)
        {
            _offered[link.Epoch] = link;
        }
        try
        {
            post(new Input.Opened(link.Epoch));
        }
        finally
        {
            if (Withdraw(link.Epoch))
            {
                await link.Socket.DisposeAsync().ConfigureAwait(false);
            }
        }
    }

    public void Accept(int epoch)
    {
        Link link;
        lock (_gate)
        {
            link = _offered[epoch];
            _offered.Remove(epoch);
            _active = link;
        }
        tasks.Spawn(() => SocketLoops.Read(link, demand, post), link.Epoch);
        tasks.Spawn(() => SocketLoops.Write(link, post), link.Epoch);
    }

    public void Send(Frame frame)
    {
        Link link;
        lock (_gate)
        {
            link = _active!;
        }
        link.Outbox.Writer.TryWrite(frame);
    }

    public void Retire(bool graceful)
    {
        Link? link;
        lock (_gate)
        {
            link = _active;
            _active = null;
        }
        if (link is null)
        {
            return;
        }
        // A graceful retire lets quit go out before the socket closes, but only for so long: a server that
        // stopped reading would otherwise hold Close forever.
        link.CancelRead();
        link.Outbox.Writer.TryComplete();
        if (graceful)
        {
            link.StartDrain(deps.Time, deps.DrainLimit);
        }
        else
        {
            link.CancelWrite();
        }
    }

    // True when the core never took the link.
    private bool Withdraw(int epoch)
    {
        lock (_gate)
        {
            return _offered.Remove(epoch);
        }
    }
}
