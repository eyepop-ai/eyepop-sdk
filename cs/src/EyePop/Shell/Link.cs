using System.Threading.Channels;
using EyePop.Core;

namespace EyePop.Shell;

/// <summary>
/// One open socket of a Pipeline with its outbox and the two loops (read and write) that share it. Loops and
/// cancellation come from different threads, so every call that touches the cancellation sources goes through one guard.
/// </summary>
internal sealed class Link(ISocket socket, int epoch)
{
    private int _live = 2;
    private bool _released;
    private ITimer? _drain;

    public ISocket Socket { get; } = socket;

    /// <summary>The core accepted this link, so its loops own the socket. Under the Pipeline's lock.</summary>
    public bool Accepted { get; set; }

    /// <summary>The epoch of the Connect that opened this socket. Everything it reports carries it.</summary>
    public int Epoch { get; } = epoch;
    public Channel<Frame> Outbox { get; } = Channel.CreateUnbounded<Frame>(new UnboundedChannelOptions { SingleReader = true });
    public CancellationTokenSource ReadCts { get; } = new();
    public CancellationTokenSource WriteCts { get; } = new();

    public void CancelRead() => Guarded(ReadCts.Cancel);

    public void CancelWrite() => Guarded(WriteCts.Cancel);

    public void StartDrain(TimeProvider time, TimeSpan limit) =>
        Guarded(() => _drain = time.CreateTimer(_ => CancelWrite(), null, limit, Timeout.InfiniteTimeSpan));

    // The reader and the writer each release the link when they end; the last one disposes what it owns.
    public void Release()
    {
        if (Interlocked.Decrement(ref _live) == 0)
        {
            Guarded(() =>
            {
                _released = true;
                _drain?.Dispose();
                ReadCts.Dispose();
                WriteCts.Dispose();
            });
        }
    }

    // A late cancel or timer can meet a link that has ended and been disposed.
    private void Guarded(Action action)
    {
        lock (this)
        {
            if (!_released)
            {
                action();
            }
        }
    }
}
