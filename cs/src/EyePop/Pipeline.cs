using System.Runtime.ExceptionServices;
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

/// <summary>What <see cref="Pipeline.Status"/> reports.</summary>
/// <param name="Id">The Pipeline's <see cref="Pipeline.Id"/>.</param>
/// <param name="State">Where the Pipeline stands with its socket.</param>
/// <param name="Reconnects">The number of reconnect attempts that followed a failure, failed attempts included.</param>
/// <param name="LastError">The latest failure: the cause of a reconnect, a Run's closing error, or a failed command. Null when there has been none.</param>
/// <param name="Malformed">The number of frames the SDK skipped because they could not be decoded.</param>
/// <param name="LastMalformed">Why the latest frame was skipped, such as <c>not JSON</c>; null when there has been none.</param>
/// <param name="Waiting">The number of sources waiting for room on the socket.</param>
public sealed record PipelineStatus(string Id, PipelineState State, int Reconnects, EyePopException? LastError, int Malformed, string? LastMalformed, int Waiting = 0);

/// <summary>
/// One pop and its sources, over one socket at a time. When the socket fails for a reason a retry can fix, it opens
/// another and sends the pop and the open sources again. Connect one with
/// <see cref="ConnectAsync(Pop, Handler[])"/>, open a <see cref="EyePop.Run"/> per source with <see cref="Run(Source)"/>, and close it with
/// <see cref="CloseAsync"/> or by disposing it. It is safe to call from several threads.
/// </summary>
public sealed class Pipeline : IAsyncDisposable
{
    private readonly object _lock = new();
    private readonly Dependencies _deps;
    private readonly long _origin;
    private readonly Handlers _handlers;
    private readonly PipelineEvents _events;
    private readonly Dictionary<string, RunFeed> _runs = new();
    private readonly BackgroundTasks _background;
    private readonly ReadDemand _demand;
    private readonly PendingAnswers _answers;
    private readonly Timers _timers;
    private readonly Links _links;
    private readonly SocketConnector _connector;
    private readonly UploadReaders _uploads;
    private State _state;
    // Closing has two halves, because a handler that closes the Pipeline cannot wait for itself: the sockets and the background work
    // end first, then the last Events are delivered.
    private Task? _stopped;
    private Task? _closed;

    private Pipeline(ResolvedConfig config, Dependencies deps, Handlers handlers, State initial)
    {
        _deps = deps;
        _handlers = handlers;
        _events = new PipelineEvents(handlers);
        _state = initial;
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

    /// <summary>Identifies this Pipeline. It stays the same across reconnects.</summary>
    public string Id { get; }

    /// <summary>
    /// Connects with the configuration from the environment, as
    /// <see cref="ConnectAsync(Pop, Config, Handler[], CancellationToken)"/> does with an empty <see cref="Config"/>.
    /// </summary>
    /// <param name="pop">What the pipeline runs.</param>
    /// <param name="handlers">Called for Messages and Events. See <see cref="Handler.On{T}"/>.</param>
    /// <returns>The connected Pipeline. Close it when you are done.</returns>
    /// <exception cref="EyePopException">See the overload that takes a <see cref="Config"/>.</exception>
    public static Task<Pipeline> ConnectAsync(Pop pop, params Handler[] handlers) => ConnectAsync(pop, new Config(), handlers);

    /// <summary>
    /// Opens the socket, sets the pop and returns when the server has applied it and the <see cref="OpenedEvent"/> handlers have run. It
    /// retries failures a retry can fix, until <paramref name="ct"/> is cancelled, a failure a retry cannot fix happens, or
    /// reconnecting has failed for <see cref="Config.GiveUpAfter"/> (15 minutes by default), when it throws the last failure. Any failure or cancellation closes the Pipeline
    /// before it is thrown, and no Event reports it. What an <see cref="OpenedEvent"/> handler throws is such a failure. Cancelling does
    /// not wait for a running handler: it keeps running, gets no <see cref="ClosedEvent"/>, and what it throws later is discarded.
    /// </summary>
    /// <param name="pop">What the pipeline runs.</param>
    /// <param name="config">Where to connect and how to authenticate. What it leaves unset comes from the environment.</param>
    /// <param name="handlers">Called for Messages and Events. See <see cref="Handler.On{T}"/>.</param>
    /// <param name="ct">Stops connecting.</param>
    /// <returns>The connected Pipeline. Close it when you are done.</returns>
    /// <exception cref="EyePopException">The kind says what ended it: <see cref="ErrorKind.InvalidConfig"/> (the configuration is missing or wrong, or the pop holds a value JSON cannot hold), <see cref="ErrorKind.ExchangeFailed"/> (key refused), <see cref="ErrorKind.UpgradeRefused"/> (socket upgrade refused), <see cref="ErrorKind.CommandRejected"/> (pop refused), <see cref="ErrorKind.Closed"/> (the server closed the socket in a way the SDK does not retry, such as close code 1009), or, after <see cref="Config.GiveUpAfter"/> (15 minutes by default) of failed attempts, the last failure, normally <see cref="ErrorKind.ConnectionFailed"/>.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="ct"/> was cancelled.</exception>
    public static async Task<Pipeline> ConnectAsync(Pop pop, Config config, Handler[] handlers, CancellationToken ct = default)
    {
        var resolved = Resolve(config);
        return await ConnectAsync(pop, resolved, Dependencies.For(resolved), ct, handlers).ConfigureAwait(false);
    }

    internal static async Task<Pipeline> ConnectAsync(Pop pop, ResolvedConfig config, Dependencies deps, CancellationToken ct = default, params Handler[] handlers)
    {
        ArgumentNullException.ThrowIfNull(pop);
        var wire = pop.ToWire();
        var pipeline = new Pipeline(config, deps, new Handlers(handlers), State.Initial(deps.Settings));
        await pipeline.OpenAsync(wire, ct).ConfigureAwait(false);
        return pipeline;
    }

    /// <summary>
    /// A single pass with the configuration from the environment, as <see cref="RunOnce(Pop, Source, Config, Handler[])"/> does with an
    /// empty <see cref="Config"/>.
    /// </summary>
    /// <param name="pop">What the pipeline runs.</param>
    /// <param name="source">What to process, and the options to process it with.</param>
    /// <param name="handlers">Called for Messages and Events. See <see cref="Handler.On{T}"/>.</param>
    public static Run RunOnce(Pop pop, Source source, params Handler[] handlers) => RunOnce(pop, source, new Config(), handlers);

    /// <summary>
    /// A single pass: connects a Pipeline, runs one source and closes the Pipeline when the Run ends, its reader stops, or it is
    /// cancelled or disposed. Returns the Run at once. Any failure, of the configuration and of connecting included, goes to
    /// the Run's reader. Read or dispose the Run: the Pipeline stays open until then. For more than one source, connect once
    /// with <see cref="ConnectAsync(Pop, Handler[])"/>.
    /// </summary>
    /// <remarks>
    /// <para>One failure reaches the program, the earliest: the reader gets it, or <see cref="EyePop.Run.DisposeAsync"/> throws what an Event
    /// handler threw when the reader got none. When the body of a loop over the Run throws and a <see cref="ClosedEvent"/> handler
    /// throws too, C# replaces the body's exception with the handler's.</para>
    /// <para>The Run's reader waits for the Event handlers, so a <see cref="FailedEvent"/> or <see cref="ClosedEvent"/> handler that waits
    /// for that reader waits forever, unless the reader is cancelled.</para>
    /// </remarks>
    /// <param name="pop">What the pipeline runs.</param>
    /// <param name="source">What to process, and the options to process it with.</param>
    /// <param name="config">Where to connect and how to authenticate. What it leaves unset comes from the environment.</param>
    /// <param name="handlers">Called for Messages and Events. See <see cref="Handler.On{T}"/>.</param>
    public static Run RunOnce(Pop pop, Source source, Config config, Handler[] handlers) =>
        RunOnce(pop, source, handlers, () =>
        {
            var resolved = Resolve(config);
            return (resolved, Dependencies.For(resolved));
        });

    internal static Run RunOnce(Pop pop, Source source, Handler[] handlers, Func<(ResolvedConfig Config, Dependencies Deps)> resolve)
    {
        try
        {
            ArgumentNullException.ThrowIfNull(pop);
            ArgumentNullException.ThrowIfNull(source);
            var (config, deps) = resolve();
            var wire = pop.ToWire();
            var taken = Taken.Source(source);
            var called = new Handlers(handlers);
            return new Run(new SinglePass(new Pipeline(config, deps, called, State.WithReservedRun(deps.Settings)), called, wire, taken));
        }
        catch (Exception refused)
        {
            return new Run(new FailedFeed(State.ReservedRunId, refused));
        }
    }

    private static ResolvedConfig Resolve(Config config)
    {
        ArgumentNullException.ThrowIfNull(config);
        return ResolvedConfig.FromEnvironment(ProcessEnvironment.Read(), config);
    }

    /// <summary>True once the server has applied the first pop, so what fails while opening after that is an <see cref="OpenedEvent"/> handler.</summary>
    internal bool PopApplied { get; private set; }

    /// <summary>Connects a new Pipeline. When it fails, the Pipeline is closed before this throws.</summary>
    internal async Task OpenAsync(Protocol.Pop pop, CancellationToken ct)
    {
        try
        {
            await CommandAsync(new Input.SetPop(pop), ct).ConfigureAwait(false);
            PopApplied = true;
            await _events.Open(ct).ConfigureAwait(false);
        }
        catch
        {
            _events.Discard();
            await StartClosing().Closed.ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>
    /// Runs the pipeline over <paramref name="source"/>. Returns the Run at once, without waiting for the server. Every outcome of
    /// the source, a refusal included, goes through the Run. When the socket is full, the source waits and its Run gets a
    /// <see cref="QueuedMessage"/>.
    /// </summary>
    /// <param name="source">What to process, and the options to process it with. The Pipeline copies all of it except the bytes of an upload.</param>
    /// <exception cref="EyePopException">Kind <see cref="ErrorKind.InvalidConfig"/>: <paramref name="source"/> holds a value JSON cannot hold, such as NaN.</exception>
    public Run Run(Source source)
    {
        ArgumentNullException.ThrowIfNull(source);
        return new(Open(Taken.Source(source)));
    }

    /// <summary>Sets the source and returns its messages. The id is the one the state reserved for this Run; null takes the next one.</summary>
    internal RunFeed Open(Source source, string? reservedId = null)
    {
        RunFeed? feed = null;
        Post(new Input.SetSource(source, reservedId), id => _runs[id] = feed = new RunFeed(id, _demand, _handlers, () => Post(new Input.StopSource(id))));
        return feed!;
    }

    /// <summary>Replaces the pop in place, under the sources already running or queued. Completes when the server answers. If it fails, the Pipeline keeps the last pop that applied.</summary>
    /// <param name="pop">The new pop.</param>
    /// <param name="ct">Stops waiting for the answer. A command already sent is not recalled.</param>
    /// <exception cref="EyePopException">The pop holds a value JSON cannot hold (<see cref="ErrorKind.InvalidConfig"/>), the server refused it (<see cref="ErrorKind.CommandRejected"/>), the Pipeline is closed (<see cref="ErrorKind.Closed"/>), or reconnecting gave up or hit a failure a retry cannot fix.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="ct"/> was cancelled before the answer arrived.</exception>
    public async Task SetPopAsync(Pop pop, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(pop);
        await CommandAsync(new Input.SetPop(pop.ToWire()), ct).ConfigureAwait(false);
    }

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

    /// <summary>
    /// Sends quit, ends every Run normally and stops reconnecting. Only this ends a Pipeline. It waits at most 5 seconds to send quit,
    /// then for the Event handlers, <see cref="ClosedEvent"/> last. Calling it again is safe: every call has the outcome of the
    /// one close. A call made by one of the Pipeline's own Event handlers does not wait for the handlers.
    /// </summary>
    /// <param name="ct">Stops waiting for the close to finish.</param>
    /// <exception cref="OperationCanceledException"><paramref name="ct"/> was cancelled while waiting.</exception>
    /// <remarks>If a <see cref="FailedEvent"/> or <see cref="ClosedEvent"/> handler threw, this throws the first such exception once the Pipeline has closed.</remarks>
    public async Task CloseAsync(CancellationToken ct = default)
    {
        var (stopped, closed) = StartClosing();
        if (_events.InHandler)
        {
            await stopped.WaitAsync(ct).ConfigureAwait(false);
            return;
        }
        await closed.WaitAsync(ct).ConfigureAwait(false);
        HandlerFailure?.Throw();
    }

    /// <summary>Closes the Pipeline, as <see cref="CloseAsync"/> does.</summary>
    public ValueTask DisposeAsync() => new(CloseAsync());

    internal int BackgroundTasks => _background.Count;

    /// <summary>True in the code a running Event handler of this Pipeline calls or awaits.</summary>
    internal bool InEventHandler => _events.InHandler;

    /// <summary>The first exception an Event handler of this Pipeline threw, if one has.</summary>
    internal ExceptionDispatchInfo? HandlerFailure => _events.Failure;

    /// <summary>Begins to close, once. The first task ends when the sockets and the background work have, the second when the Event handlers have too.</summary>
    internal (Task Stopped, Task Closed) StartClosing()
    {
        lock (_lock)
        {
            if (_stopped is null || _closed is null)
            {
                Post(new Input.Quit());
                _background.Cancel();
                // On the pool, so no handler ever runs under this lock.
                _stopped = Task.Run(StopBackground);
                _closed = Task.Run(() => FinishClosing(_stopped));
            }
            return (_stopped, _closed);
        }
    }

    private async Task StopBackground()
    {
        await _background.WhenAllEnded(CancellationToken.None).ConfigureAwait(false);
        _background.Dispose();
    }

    private async Task FinishClosing(Task stopped)
    {
        try
        {
            await stopped.ConfigureAwait(false);
        }
        finally
        {
            _events.Publish(new ClosedEvent());
        }
        await _events.WhenDelivered().ConfigureAwait(false);
    }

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

    // One lock for every step, so outputs reach their owners in the order the core produced them.
    // onIssued receives the id issued for the input before any other output is routed.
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
            case Output.CloseRun close:
                CloseRun(close);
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
                RetireSocket(graceful: !idle.Reason.SocketFailed);
                if (idle.Reason is IdleReason.GaveUp gaveUp)
                {
                    _events.Publish(new FailedEvent(gaveUp.Cause.ToCause()));
                }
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
        if (_runs.TryGetValue(deliver.RunId, out var run))
        {
            run.Enqueue(deliver.Message);
        }
    }

    private void CloseRun(Output.CloseRun close)
    {
        if (_runs.Remove(close.RunId, out var run))
        {
            run.Complete(close.Error);
        }
        _uploads.Close(close.RunId);
    }

    private void RetireSocket(bool graceful)
    {
        _uploads.CloseAll();
        _links.Retire(graceful);
    }

    // The epoch is read under the same lock hold that posts the failure, so a step in between cannot aim it at a newer socket.
    private void FailCurrentSocket(Failure failure)
    {
        lock (_lock)
        {
            Post(new Input.Failed(_state.Epoch, failure));
        }
    }

    // The lock is re-entrant: this outer hold keeps any other step from coming between the throw and the failure.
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
            return new Backlog(_answers.Count, _runs.Values.Any(run => run.Full));
        }
    }
}
