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

    /// <summary>True in the code a running handler calls or awaits. Waiting there for the handlers to finish would never end.</summary>
    public bool InHandler => _call.Value is { Running: true };

    /// <summary>
    /// Tells the <see cref="OpenedEvent"/> handlers, then lets the other Events through. The first handler that throws stops the
    /// rest. Cancelling <paramref name="ct"/> leaves a running handler behind, and what it throws later is lost.
    /// </summary>
    public async Task Open(CancellationToken ct)
    {
        var opened = new OpenedEvent();
        foreach (var handler in handlers.For(opened))
        {
            ct.ThrowIfCancellationRequested();
            // On the pool, so a handler that blocks its thread cannot hold up the cancellation either.
            var running = Task.Run(() => Run(handler, opened), CancellationToken.None);
            try
            {
                await running.WaitAsync(ct).ConfigureAwait(false);
            }
            catch (Exception e)
            {
                if (running.IsCompleted && !running.IsCompletedSuccessfully)
                {
                    // The handler can throw just as ct is cancelled, when e is the cancellation. One that threw a cancellation of its own has no Exception.
                    _failure = ExceptionDispatchInfo.Capture(running.Exception?.InnerException ?? e);
                }
                _ = running.ContinueWith(left => left.Exception, TaskContinuationOptions.OnlyOnFaulted);
                throw;
            }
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

    /// <summary>Waits for every Event published so far. Returns the first exception a handler threw, if any did.</summary>
    public async Task<ExceptionDispatchInfo?> WhenDelivered()
    {
        Task delivered;
        lock (_gate)
        {
            delivered = _delivered;
        }
        await delivered.ConfigureAwait(false);
        return _failure;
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
            try
            {
                await Run(handler, notice).ConfigureAwait(false);
            }
            catch (Exception e)
            {
                _failure ??= ExceptionDispatchInfo.Capture(e);
            }
        }
    }

    private async Task Run(Handler handler, object notice)
    {
        // Work the handler starts and leaves behind keeps this value, so the end of the handler has to be visible through it.
        var call = new Call { Running = true };
        _call.Value = call;
        try
        {
            await handler.Handle(notice).ConfigureAwait(false);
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
