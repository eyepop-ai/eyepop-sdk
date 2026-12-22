using System.Runtime.CompilerServices;
using EyePop.Core;
using EyePop.Protocol;

namespace EyePop.Shell;

/// <summary>
/// The feed of the one Run of a Pipeline it owns: it connects the Pipeline, runs the source and closes the Pipeline, whichever way
/// the Run ends. Every failure on the way goes to the reader, the earliest one when there are several.
/// </summary>
internal sealed class SinglePass : IRunFeed
{
    private readonly object _gate = new();
    private readonly Pipeline _pipeline;
    private readonly Handlers _handlers;
    private readonly Task<RunFeed?> _started;
    private volatile bool _cancelled;
    private volatile bool _read;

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
        _read = true;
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
                catch
                {
                    failed = true;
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
            try
            {
                await _pipeline.CloseAsync().ConfigureAwait(false);
            }
            catch when (failed)
            {
                // The reader already has the earlier failure.
            }
        }
    }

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
        try
        {
            await _pipeline.CloseAsync().ConfigureAwait(false);
        }
        catch when (_read)
        {
            // The reader got this failure, or an earlier one that this must not replace.
        }
    }

    // Null when the Run was cancelled before its source was sent.
    private async Task<RunFeed?> Start(Protocol.Pop pop, Source source)
    {
        try
        {
            await _pipeline.OpenAsync(pop, CancellationToken.None).ConfigureAwait(false);
        }
        catch (EyePopException) when (_cancelled)
        {
            // A cancelled Run ends stopped and without an error.
            return null;
        }
        lock (_gate)
        {
            return _cancelled ? null : _pipeline.Open(source, Id);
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
