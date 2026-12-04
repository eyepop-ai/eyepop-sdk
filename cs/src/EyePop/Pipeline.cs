using System.Text.Json.Nodes;
using EyePop.Core;
using EyePop.Protocol;
using EyePop.Shell;

namespace EyePop;

/// <summary>Where a <see cref="Pipeline"/> stands with its socket, for <see cref="PipelineStatus.State"/>.</summary>
public enum PipelineState
{
    /// <summary>A socket is being opened.</summary>
    Connecting,
    /// <summary>A socket is open.</summary>
    Open,
    /// <summary>The Pipeline is waiting before its next reconnect attempt.</summary>
    BackingOff,
    /// <summary>There is no socket and no reconnect is pending. The next command opens a socket.</summary>
    Idle,
    /// <summary><see cref="Pipeline.CloseAsync"/> was called. Every later command fails with <see cref="ErrorKind.Closed"/>.</summary>
    Closed,
}

/// <summary>The format of the graph <see cref="Pipeline.GetGraphAsync"/> asks for.</summary>
public enum GraphFormat
{
    /// <summary>Graphviz DOT text.</summary>
    Dot,
    /// <summary>A PNG image.</summary>
    Png,
    /// <summary>A PDF document.</summary>
    Pdf,
}

/// <summary>
/// What <see cref="Pipeline.Status"/> reports.
/// </summary>
/// <param name="Id">The Pipeline's <see cref="Pipeline.Id"/>.</param>
/// <param name="State">Where the Pipeline stands with its socket.</param>
/// <param name="Reconnects">The number of reconnect attempts that followed a failure, failed attempts included.</param>
/// <param name="LastError">The latest failure: the cause of a reconnect, a Job's closing error, or a failed command. Null when there has been none.</param>
/// <param name="Malformed">The number of frames the SDK skipped: binary frames, text that is not JSON, JSON that is not an object with a string <c>type</c>, and a known message with a missing or wrong field.</param>
/// <param name="LastMalformed">Why the latest frame was skipped, as the decoder words it, such as <c>not JSON</c>; null when there has been none.</param>
/// <param name="Waiting">The number of sources waiting for room on the socket.</param>
public sealed record PipelineStatus(string Id, PipelineState State, int Reconnects, EyePopException? LastError, int Malformed, string? LastMalformed, int Waiting = 0);

/// <summary>
/// One pop and its sources, over one socket at a time. It outlives its socket: when one fails for a reason a
/// retry can fix, it opens another and sends the pop and the open sources again. Connect one with
/// <see cref="ConnectAsync(Config, Pop, CancellationToken)"/>, open a <see cref="Job"/> per source with <see cref="SetSource"/>, and close it with
/// <see cref="CloseAsync"/> or by disposing it. It is safe to call from several threads.
/// </summary>
public sealed class Pipeline : IAsyncDisposable
{
    private readonly object _lock = new();
    private readonly Dependencies _deps;
    private readonly long _origin;
    private readonly Dictionary<string, Job> _jobs = new();
    private readonly BackgroundTasks _background;
    private readonly ReadDemand _demand;
    private readonly PendingAnswers _answers;
    private readonly Timers _timers;
    private readonly Links _links;
    private readonly SocketConnector _connector;
    private readonly UploadReaders _uploads;
    private State _state;
    private bool _closing;

    private Pipeline(Config config, Dependencies deps)
    {
        _deps = deps;
        _state = State.Initial(deps.Settings);
        _origin = deps.Time.GetTimestamp();
        Id = Guid.NewGuid().ToString();
        Post post = input => Post(input);
        Func<State> current = () => Volatile.Read(ref _state);
        _background = new BackgroundTasks(post, FailCurrentSocket);
        _demand = new ReadDemand(ReadBacklog);
        _answers = new PendingAnswers(_demand);
        _timers = new Timers(deps.Time, _background, PostOrFailCurrentSocket);
        _links = new Links(deps, _background, _demand, post);
        _connector = new SocketConnector(config.PipelineUrl, deps, _background, _links, post, current);
        _uploads = new UploadReaders(_background, post, current);
    }

    /// <summary>Made by the SDK when the Pipeline opens. It stays the same across reconnects.</summary>
    public string Id { get; }

    /// <summary>
    /// Opens the socket, sets the pop and returns when the server has applied it. It retries failures a retry can fix, until
    /// <paramref name="ct"/> is cancelled, a failure a retry cannot fix happens, or reconnecting has failed for 15 minutes, when it
    /// throws the last failure. Any failure or cancellation closes the Pipeline before it is thrown.
    /// </summary>
    /// <param name="config">Where to connect and how to authenticate.</param>
    /// <param name="pop">What the pipeline runs.</param>
    /// <param name="ct">Stops connecting.</param>
    /// <returns>The connected Pipeline. Close it when you are done.</returns>
    /// <exception cref="EyePopException">The kind says what ended it: <see cref="ErrorKind.ExchangeFailed"/> (key refused), <see cref="ErrorKind.UpgradeRefused"/> (socket upgrade refused), <see cref="ErrorKind.CommandRejected"/> (pop refused), <see cref="ErrorKind.Closed"/> (the server closed the socket in a way the SDK does not retry, such as close code 1009), or, after 15 minutes of failed attempts, the last failure, normally <see cref="ErrorKind.ConnectionFailed"/>.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="ct"/> was cancelled.</exception>
    public static Task<Pipeline> ConnectAsync(Config config, Pop pop, CancellationToken ct = default) =>
        ConnectAsync(config, pop, Dependencies.For(config), ct);

    internal static async Task<Pipeline> ConnectAsync(Config config, Pop pop, Dependencies deps, CancellationToken ct = default)
    {
        var pipeline = new Pipeline(config, deps);
        try
        {
            await pipeline.SetPopAsync(pop, ct).ConfigureAwait(false);
            return pipeline;
        }
        catch
        {
            await pipeline.CloseAsync().ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>
    /// Returns the Job at once, without waiting for the server. Every outcome of the source, a refusal included, goes through the
    /// Job. When the socket is full, the source waits and its Job gets a <see cref="Queued"/> message.
    /// </summary>
    /// <param name="source">What to process, and the options to process it with.</param>
    public Job SetSource(Source source)
    {
        Job? job = null;
        Post(new Input.SetSource(source), id => _jobs[id] = job = new Job(id, _demand, () => Post(new Input.StopSource(id))));
        // The core issues an id for every SetSource, so the callback has run.
        return job!;
    }

    /// <summary>Replaces the pop in place, under the sources already running or queued. Completes when the server answers. If it fails, the Pipeline keeps the last pop that applied.</summary>
    /// <param name="pop">The new pop.</param>
    /// <param name="ct">Stops waiting for the answer. A command already sent is not recalled.</param>
    /// <exception cref="EyePopException">The server refused the pop (<see cref="ErrorKind.CommandRejected"/>), the Pipeline is closed (<see cref="ErrorKind.Closed"/>), or reconnecting gave up or hit a failure a retry cannot fix.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="ct"/> was cancelled before the answer arrived.</exception>
    public async Task SetPopAsync(Pop pop, CancellationToken ct = default) =>
        await CommandAsync(new Input.SetPop(pop), ct).ConfigureAwait(false);

    /// <summary>Asks the server for a graph of the running pipeline. Returns the server's answer as raw JSON.</summary>
    /// <param name="format">The graph format.</param>
    /// <param name="verbose">Sent to the server as its <c>verbose</c> option. Null sends none.</param>
    /// <param name="ct">Stops waiting for the answer.</param>
    /// <exception cref="EyePopException">The server refused the command (<see cref="ErrorKind.CommandRejected"/>), the Pipeline is closed (<see cref="ErrorKind.Closed"/>), or a refused <see cref="SetPopAsync"/> left the Pipeline without a pop, which fails every command at once with that same <see cref="ErrorKind.CommandRejected"/> until a <see cref="SetPopAsync"/> succeeds.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="ct"/> was cancelled before the answer arrived.</exception>
    public Task<JsonNode> GetGraphAsync(GraphFormat format, bool? verbose = null, CancellationToken ct = default) =>
        CommandAsync(new Input.GetGraph(ToCore(format), verbose), ct);

    /// <summary>Completes when the server answers.</summary>
    /// <param name="ct">Stops waiting for the answer.</param>
    /// <exception cref="EyePopException">The Pipeline is closed (<see cref="ErrorKind.Closed"/>), or a refused <see cref="SetPopAsync"/> left it without a pop and this fails at once with that <see cref="ErrorKind.CommandRejected"/>.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="ct"/> was cancelled before the answer arrived.</exception>
    public async Task PingAsync(CancellationToken ct = default) =>
        await CommandAsync(new Input.Ping(), ct).ConfigureAwait(false);

    /// <summary>A snapshot of the Pipeline's state. It does not wait for the server.</summary>
    /// <remarks>It may show a change a moment before the Jobs and commands that change affects see it.</remarks>
    public PipelineStatus Status()
    {
        var state = Volatile.Read(ref _state);
        var phase = state.Phase switch
        {
            Phase.Idle => PipelineState.Idle,
            Phase.Open => PipelineState.Open,
            Phase.Closed => PipelineState.Closed,
            Phase.Connecting => PipelineState.Connecting,
            Phase.BackingOff => PipelineState.BackingOff,
            _ => throw new InvalidOperationException("Phase is a closed set"),
        };
        return new PipelineStatus(Id, phase, state.Diagnostics.Reconnects, state.Diagnostics.LastError, state.Diagnostics.Malformed, state.Diagnostics.LastMalformed, state.Waiting.Count);
    }

    /// <summary>Sends quit, ends every Job normally and stops reconnecting. Only this ends a Pipeline. It waits at most 5 seconds to send quit. Calling it again is safe.</summary>
    /// <param name="ct">Stops waiting for the close to finish.</param>
    /// <exception cref="OperationCanceledException"><paramref name="ct"/> was cancelled while waiting.</exception>
    public async Task CloseAsync(CancellationToken ct = default)
    {
        lock (_lock)
        {
            if (!_closing)
            {
                _closing = true;
                Post(new Input.Quit());
                _background.Cancel();
            }
        }
        await _background.WhenAllEnded(ct).ConfigureAwait(false);
        _background.Dispose();
    }

    /// <summary>Closes the Pipeline, as <see cref="CloseAsync"/> does.</summary>
    public ValueTask DisposeAsync() => new(CloseAsync());

    /// <summary>How many background tasks run now. The soak test checks it stays flat across reconnects.</summary>
    internal int BackgroundTasks => _background.Count;

    private static GetGraphFormat ToCore(GraphFormat format) => format switch
    {
        GraphFormat.Dot => GetGraphFormat.Dot,
        GraphFormat.Png => GetGraphFormat.Png,
        GraphFormat.Pdf => GetGraphFormat.Pdf,
        _ => throw new ArgumentOutOfRangeException(nameof(format)),
    };

    private Task<JsonNode> CommandAsync(Input command, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return _answers.Ask(issued => Post(command, issued), ct);
    }

    /// <summary>
    /// Steps the core with the input, routes what it answers and returns the state it left. Every step runs under
    /// one lock, so outputs reach their owners in the order the core produced them. <paramref name="onIssued"/> receives
    /// the id the core issues for the input, in the same step, before any other output is routed.
    /// </summary>
    private State Post(Input input, Action<string>? onIssued = null)
    {
        lock (_lock)
        {
            var moment = new Moment(_deps.Time.GetUtcNow(), _deps.Random(), _deps.Time.GetElapsedTime(_origin));
            var (state, outputs) = Machine.Step(_state, input, moment);
            Volatile.Write(ref _state, state);
            foreach (var output in outputs)
            {
                Route(output, onIssued);
            }
            _demand.Signal();
            return state;
        }
    }

    // Always under _lock.
    private void Route(Output output, Action<string>? onIssued)
    {
        switch (output)
        {
            case Output.Issued issued:
                onIssued?.Invoke(issued.Id);
                break;
            case Output.Send send:
                _links.Send(send.Frame);
                break;
            case Output.Deliver deliver:
                Deliver(deliver);
                break;
            case Output.CloseJob close:
                CloseJob(close);
                break;
            case Output.Completed completed:
                _answers.Complete(completed.CommandId, completed.Result);
                break;
            case Output.CommandFailed failed:
                _answers.Fail(failed.CommandId, failed.Error);
                break;
            case Output.Connect connect:
                _connector.Start(connect);
                break;
            case Output.Accept accept:
                _links.Accept(accept.Epoch);
                break;
            case Output.CloseSocket:
                RetireSocket(graceful: false);
                break;
            case Output.GoIdle idle:
                _connector.Cancel();
                RetireSocket(graceful: !idle.SocketFailed);
                break;
            case Output.StartTimer start:
                _timers.Start(start.Id, start.Delay);
                break;
            case Output.CancelTimer cancel:
                _timers.Cancel(cancel.Id);
                break;
            case Output.ReadUpload read:
                _uploads.StartRead(read);
                break;
        }
    }

    private void Deliver(Output.Deliver deliver)
    {
        if (_jobs.TryGetValue(deliver.JobId, out var job))
        {
            job.Enqueue(deliver.Message);
        }
    }

    private void CloseJob(Output.CloseJob close)
    {
        if (_jobs.Remove(close.JobId, out var job))
        {
            job.Complete(close.Error);
        }
        _uploads.Close(close.JobId);
    }

    private void RetireSocket(bool graceful)
    {
        _uploads.CloseAll();
        _links.Retire(graceful);
    }

    // Work that belongs to no socket fails the current one. The epoch is read in the same hold of the lock that
    // reports it, so a step in between cannot aim the failure at a newer socket.
    private void FailCurrentSocket(Failure failure)
    {
        lock (_lock)
        {
            Post(new Input.Failed(_state.Epoch, failure));
        }
    }

    // A timer belongs to no socket: if stepping its input throws, the current socket fails. The lock is re-entrant,
    // so this outer hold spans both the throw and the failure, and no other step can come between them.
    private State PostOrFailCurrentSocket(Input input)
    {
        lock (_lock)
        {
            try
            {
                return Post(input);
            }
            catch (Exception error) when (error is not OperationCanceledException && !_background.Cancelled)
            {
                FailCurrentSocket(new Failure.Unexpected());
                return _state;
            }
        }
    }

    private Backlog ReadBacklog()
    {
        lock (_lock)
        {
            return new Backlog(_answers.Count, _jobs.Values.Any(job => !job.Abandoned && job.Buffered >= Job.BufferLimit));
        }
    }
}
