using System.Runtime.ExceptionServices;
using EyePop.Protocol;

namespace EyePop.Shell;

/// <summary>
/// Calls the Event handlers of one Pipeline, one Event at a time in the order they happened, on no caller's thread or lock. An
/// Event waits until the Pipeline has connected; when connecting fails, none is ever delivered. Thread-safe.
/// </summary>
internal sealed class PipelineEvents(Handlers handlers)
{
    private readonly object _gate = new();
    private readonly AsyncLocal<Call?> _call = new();
    private readonly TaskCompletionSource<bool> _connected = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private Task _delivered = Task.CompletedTask;
    private ExceptionDispatchInfo? _failure;
    private volatile Task<ExceptionDispatchInfo?>? _opening;

    /// <summary>The token of the reader of a single pass. A handler that was cancelled with it has not failed.</summary>
    public CancellationToken ReaderToken { get; set; }

    /// <summary>True in the code a running handler calls or awaits. Waiting there for the handlers to finish would never end.</summary>
    public bool InHandler => _call.Value is { Running: true };

    /// <summary>
    /// The first exception a handler threw, if any did. It includes one from a handler that <see cref="Open"/> left behind, once that
    /// handler has ended.
    /// </summary>
    public ExceptionDispatchInfo? Failure => _failure ?? (_opening is { IsCompletedSuccessfully: true } ended ? FailureIn(ended.Result) : null);

    /// <summary>
    /// Tells the <see cref="OpenedEvent"/> handlers, then lets the other Events through. The first handler that throws stops the
    /// rest. Cancelling <paramref name="ct"/> leaves a running handler behind.
    /// </summary>
    public async Task Open(CancellationToken ct)
    {
        var opened = new OpenedEvent();
        foreach (var handler in handlers.For(opened))
        {
            ct.ThrowIfCancellationRequested();
            // On the pool, so a handler that blocks its thread cannot hold up the cancellation either.
            var opening = Task.Run(() => Run(handler, opened), CancellationToken.None);
            _opening = opening;
            (await opening.WaitAsync(ct).ConfigureAwait(false))?.Throw();
        }
        _connected.TrySetResult(true);
    }

    /// <summary>Connecting failed: whoever connected gets the failure, so no Event reports it again.</summary>
    public void Discard() => _connected.TrySetResult(false);

    public void Publish(object notice)
    {
        lock (_gate)
        {
            var earlier = _delivered;
            _delivered = Task.Run(() => Deliver(notice, earlier));
        }
    }

    /// <summary>Waits for every Event published so far.</summary>
    public Task WhenDelivered()
    {
        lock (_gate)
        {
            return _delivered;
        }
    }

    private async Task Deliver(object notice, Task earlier)
    {
        await earlier.ConfigureAwait(false);
        if (!await _connected.Task.ConfigureAwait(false))
        {
            return;
        }
        foreach (var handler in handlers.For(notice))
        {
            var thrown = await Run(handler, notice).ConfigureAwait(false);
            _failure ??= FailureIn(thrown);
        }
    }

    // The reader's own cancellation, which a handler passed on, is no failure of the handler.
    private ExceptionDispatchInfo? FailureIn(ExceptionDispatchInfo? thrown) =>
        thrown?.SourceException is OperationCanceledException e && ReaderToken.IsCancellationRequested && e.CancellationToken == ReaderToken
            ? null
            : thrown;

    // Returns what the handler threw, so that an exception nobody waits for never becomes an unobserved one.
    private async Task<ExceptionDispatchInfo?> Run(Handler handler, object notice)
    {
        // Work the handler starts and leaves behind keeps this value, so the end of the handler has to be visible through it.
        var call = new Call { Running = true };
        _call.Value = call;
        try
        {
            await handler.Handle(notice).ConfigureAwait(false);
            return null;
        }
        catch (Exception e)
        {
            return ExceptionDispatchInfo.Capture(e);
        }
        finally
        {
            call.Running = false;
        }
    }

    private sealed class Call
    {
        public volatile bool Running;
    }
}
