using System.Runtime.CompilerServices;
using EyePop.Core;
using EyePop.Protocol;

namespace EyePop.Shell;

/// <summary>
/// The feed of the one Run of a Pipeline it owns: it connects the Pipeline, runs the source and closes the Pipeline, whichever way
/// the Run ends. One failure reaches the program, the earliest: the reader gets it, or disposal throws it when the reader got none.
/// The caller's own cancellation is no failure.
/// </summary>
internal sealed class SinglePass : IRunFeed
{
    private readonly object _gate = new();
    private readonly Pipeline _pipeline;
    private readonly Handlers _handlers;
    private readonly Task<RunFeed?> _started;
    private readonly CancellationTokenSource _abandoned = new();
    private volatile bool _cancelled;
    private int _failureGiven;

    /// <summary>Takes a Pipeline whose state reserved an id for this Run, and that nothing has connected yet.</summary>
    public SinglePass(Pipeline pipeline, Handlers handlers, Protocol.Pop pop, Source source)
    {
        _pipeline = pipeline;
        _handlers = handlers;
        _started = Task.Run(() => Start(pop, source));
        // When nobody reads the Run, its failure must not surface as an unobserved exception.
        _started.ContinueWith(started => started.Exception, TaskContinuationOptions.OnlyOnFaulted);
    }

    public string Id => State.ReservedRunId;

    public async IAsyncEnumerable<RunMessage> Read([EnumeratorCancellation] CancellationToken ct)
    {
        _pipeline.ReaderToken = ct;
        var failed = false;
        var ended = false;
        IAsyncEnumerator<RunMessage>? messages = null;
        try
        {
            while (true)
            {
                RunMessage? message;
                try
                {
                    messages ??= (await Started(ct).ConfigureAwait(false))?.Read(ct).GetAsyncEnumerator(ct);
                    message = messages is not null && await messages.MoveNextAsync().ConfigureAwait(false) ? messages.Current
                        : _cancelled && !ended ? await Stopped().ConfigureAwait(false)
                        : null;
                }
                catch (Exception e)
                {
                    failed = true;
                    if (e is OperationCanceledException && ct.IsCancellationRequested)
                    {
                        // Else closing would wait for an OpenedEvent handler that hangs.
                        _abandoned.Cancel();
                    }
                    // A handler can throw a cancellation of its own just as the reader is cancelled. That one is a failure, and the reader gets it.
                    if (e is not OperationCanceledException cancellation || !ct.IsCancellationRequested || cancellation.CancellationToken != ct)
                    {
                        TakeFailure();
                    }
                    throw;
                }
                if (message is null)
                {
                    break;
                }
                ended |= message is EndMessage;
                yield return message;
            }
        }
        finally
        {
            if (messages is not null)
            {
                await messages.DisposeAsync().ConfigureAwait(false);
            }
            await Close(failed, ct).ConfigureAwait(false);
        }
    }

    // Always waits for the socket to close, and no longer for the handlers once ct is cancelled. A reader that stops here has its
    // outcome already, so ct does not change it, and what a handler threw is left to disposal.
    private async Task Close(bool failed, CancellationToken ct)
    {
        var (stopped, closed) = _pipeline.StartClosing();
        await stopped.ConfigureAwait(false);
        if (_pipeline.InEventHandler)
        {
            return;
        }
        try
        {
            await closed.WaitAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return;
        }
        if (!failed && !ct.IsCancellationRequested && TakeFailure())
        {
            _pipeline.HandlerFailure?.Throw();
        }
    }

    /// <summary>True once, for the reader or the disposal that settles which failure the program gets, if any.</summary>
    private bool TakeFailure() => Interlocked.Exchange(ref _failureGiven, 1) == 0;

    // The Pipeline closes even when nobody reads the Run, so the reader makes the end the server would have sent.
    public void Cancel()
    {
        lock (_gate)
        {
            _cancelled = true;
        }
        _pipeline.StartClosing();
    }

    public async ValueTask DisposeAsync()
    {
        Cancel();
        await Close(failed: false, CancellationToken.None).ConfigureAwait(false);
    }

    // Null when the Run was cancelled before its source was sent.
    private async Task<RunFeed?> Start(Protocol.Pop pop, Source source)
    {
        try
        {
            await _pipeline.OpenAsync(pop, _abandoned.Token).ConfigureAwait(false);
            lock (_gate)
            {
                return _cancelled ? null : _pipeline.Open(source, Id);
            }
        }
        catch (EyePopException e) when (_cancelled && !_pipeline.PopApplied && e is { Kind: ErrorKind.Closed, CloseCode: null })
        {
            // Cancelling closed the Pipeline under the pop. A cancelled Run ends stopped and without an error.
            return null;
        }
        catch
        {
            // Nobody else closes the Pipeline of a Run that is never read.
            _pipeline.StartClosing();
            throw;
        }
    }

    private Task<RunFeed?> Started(CancellationToken ct) =>
        !_started.IsCompleted && _pipeline.InEventHandler
            ? throw new InvalidOperationException("a Run cannot be read in the OpenedEvent handler of its own Pipeline: its source starts when that handler returns")
            : _started.WaitAsync(ct);

    private async ValueTask<RunMessage> Stopped()
    {
        var stopped = new EndMessage(Id, EndMessageReason.Stopped);
        await _handlers.Tell(stopped, Id).ConfigureAwait(false);
        return stopped;
    }
}
