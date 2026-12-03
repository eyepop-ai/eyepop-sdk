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
    private readonly Config _config;
    private readonly Dependencies _deps;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly Dictionary<int, CancellationTokenSource> _timers = new();
    private readonly HashSet<Task> _tasks = new();
    private readonly Dictionary<string, TaskCompletionSource<JsonNode>> _commands = new();
    private readonly Dictionary<string, Job> _jobs = new();
    private readonly UploadReaders _uploads = new();

    private readonly long _origin;
    private State _state;
    private Link? _link;
    private Token? _token;
    private CancellationTokenSource? _connectCts;
    private Link? _opening;
    private int _pulling;
    private TaskCompletionSource _wake = NewWake();
    private bool _closing;
    private bool _disposed;

    private Pipeline(Config config, Dependencies deps)
    {
        _config = config;
        _deps = deps;
        _state = State.Initial(deps.Settings);
        _origin = deps.Time.GetTimestamp();
        Id = Guid.NewGuid().ToString();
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
        lock (_lock)
        {
            Apply(new Input.SetSource(source), id => _jobs[id] = job = new Job(this, id));
        }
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
    public PipelineStatus Status()
    {
        lock (_lock)
        {
            var state = _state.Phase switch
            {
                Phase.Open => PipelineState.Open,
                Phase.Closed => PipelineState.Closed,
                Phase.Connecting => PipelineState.Connecting,
                Phase.BackingOff => PipelineState.BackingOff,
                _ => PipelineState.Idle,
            };
            return new PipelineStatus(Id, state, _state.Reconnects, _state.LastError, _state.Malformed, _state.LastMalformed, _state.Waiting.Count);
        }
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
                Apply(new Input.Quit());
                _lifetime.Cancel();
            }
        }
        // Looped, because a task that was starting when the snapshot was taken is waited for by the next one.
        while (true)
        {
            Task[] tasks;
            lock (_lock)
            {
                tasks = _tasks.ToArray();
            }
            if (tasks.Length == 0)
            {
                break;
            }
            await Task.WhenAll(tasks).WaitAsync(ct).ConfigureAwait(false);
        }
        lock (_lock)
        {
            if (!_disposed)
            {
                _disposed = true;
                _lifetime.Dispose();
            }
        }
    }

    /// <summary>Closes the Pipeline, as <see cref="CloseAsync"/> does.</summary>
    public ValueTask DisposeAsync() => new(CloseAsync());

    /// <summary>How many background tasks run now. The soak test checks it stays flat across reconnects.</summary>
    internal int BackgroundTasks
    {
        get
        {
            lock (_lock)
            {
                return _tasks.Count;
            }
        }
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
        var answer = new TaskCompletionSource<JsonNode>(TaskCreationOptions.RunContinuationsAsynchronously);
        string? issued = null;
        lock (_lock)
        {
            Apply(command, id => _commands[issued = id] = answer);
        }
        if (!ct.CanBeCanceled)
        {
            return answer.Task;
        }
        // A cancelled command stops counting as demand for the reader; a late answer for its id is then ignored.
        var forget = ct.Register(() =>
        {
            lock (_lock)
            {
                if (issued is not null && _commands.Remove(issued))
                {
                    Signal();
                }
            }
        });
        answer.Task.ContinueWith(_ => forget.Dispose(), TaskScheduler.Default);
        return answer.Task.WaitAsync(ct);
    }

    internal void Stop(Job job)
    {
        lock (_lock)
        {
            Apply(new Input.StopSource(job.Id));
        }
    }

    internal void BeginPull()
    {
        lock (_lock)
        {
            _pulling++;
            Signal();
        }
    }

    internal void EndPull()
    {
        lock (_lock)
        {
            _pulling--;
            Signal();
        }
    }

    internal void Wake()
    {
        lock (_lock)
        {
            Signal();
        }
    }

    // Always under _lock.

    private void Apply(Input input, Action<string>? issued = null)
    {
        var (state, outputs) = Machine.Step(_state, input, new Moment(_deps.Time.GetUtcNow(), _deps.Random(), _deps.Time.GetElapsedTime(_origin)));
        _state = state;
        foreach (var output in outputs)
        {
            Handle(output, issued);
        }
        Signal();
    }

    private void Handle(Output output, Action<string>? issued)
    {
        switch (output)
        {
            case Output.Issued i:
                issued?.Invoke(i.Id);
                break;
            case Output.Send send:
                _link!.Outbox.Writer.TryWrite(send.Frame);
                break;
            case Output.Deliver deliver:
                if (_jobs.TryGetValue(deliver.JobId, out var target))
                {
                    target.Enqueue(deliver.Message);
                }
                break;
            case Output.CloseJob close:
                if (_jobs.Remove(close.JobId, out var closed))
                {
                    closed.Complete(close.Error);
                }
                DisposeOutsideLock(_uploads.TakeAll(close.JobId));
                break;
            case Output.Completed completed:
                if (_commands.Remove(completed.CommandId, out var answer))
                {
                    answer.TrySetResult(completed.Result);
                }
                break;
            case Output.CommandFailed failed:
                if (_commands.Remove(failed.CommandId, out var refused))
                {
                    refused.TrySetException(failed.Error);
                }
                break;
            case Output.Connect connect:
                StartConnect(connect);
                break;
            case Output.Accept:
                var link = _opening!;
                link.Accepted = true;
                _link = link;
                Spawn(() => ReadLoop(link), link.Epoch);
                Spawn(() => WriteLoop(link), link.Epoch);
                break;
            case Output.CloseSocket:
                RetireLink(graceful: false);
                break;
            case Output.GoIdle idle:
                CancelConnect();
                RetireLink(graceful: !idle.SocketFailed);
                break;
            case Output.StartTimer start:
                var cts = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
                _timers[start.Id] = cts;
                // Created here, under the lock, so the delay counts from the moment the core asked for it.
                var wait = Task.Delay(start.Delay, _deps.Time, cts.Token);
                Spawn(() => RunTimer(start.Id, wait), epoch: null);
                break;
            case Output.CancelTimer cancel:
                if (_timers.Remove(cancel.Id, out var stopped))
                {
                    stopped.Cancel();
                    stopped.Dispose();
                }
                break;
            case Output.ReadUpload read:
                Spawn(() => ReadUpload(read), read.Epoch);
                break;
        }
    }

    // The reader runs only while a Job is pulled or a command awaits its answer, and never while a Job
    // holds a full buffer.
    private bool Wanted() =>
        (_commands.Count > 0 || _pulling > 0) && !_jobs.Values.Any(job => !job.Abandoned && job.Buffered >= Job.BufferLimit);

    private static TaskCompletionSource NewWake() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    private void Signal()
    {
        var woken = _wake;
        _wake = NewWake();
        woken.TrySetResult();
    }

    private async Task AwaitDemand(CancellationToken ct)
    {
        while (true)
        {
            Task changed;
            lock (_lock)
            {
                if (Wanted())
                {
                    return;
                }
                changed = _wake.Task;
            }
            await changed.WaitAsync(ct).ConfigureAwait(false);
        }
    }

    private void StartConnect(Output.Connect connect)
    {
        _connectCts?.Cancel();
        var cts = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _connectCts = cts;
        Spawn(() => RunConnect(connect, cts), connect.Epoch);
    }

    private void CancelConnect()
    {
        _connectCts?.Cancel();
    }

    private async Task RunConnect(Output.Connect connect, CancellationTokenSource cts)
    {
        var ct = cts.Token;
        try
        {
            var jwt = await CurrentJwt(connect, ct).ConfigureAwait(false);
            if (jwt.Failed)
            {
                return;
            }
            var socket = await OpenSocket(connect.Epoch, jwt.Value, ct).ConfigureAwait(false);
            if (socket is not null)
            {
                var link = new Link(socket, connect.Epoch);
                try
                {
                    Attach(link);
                }
                finally
                {
                    // Whoever owns the socket closes it: the loops once the core accepted it, otherwise this task, awaited
                    // here so CloseAsync returns only after a socket that arrived too late, or that Attach choked on, is closed.
                    bool accepted;
                    lock (_lock)
                    {
                        accepted = link.Accepted;
                    }
                    if (!accepted)
                    {
                        await socket.DisposeAsync().ConfigureAwait(false);
                    }
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            // Something the transport should not throw: the attempt failed, and a retry may work.
            Fail(connect.Epoch, new Failure.Unexpected());
        }
        finally
        {
            // Forget it before disposing, so a later cancel never meets a disposed source.
            lock (_lock)
            {
                if (_connectCts == cts)
                {
                    _connectCts = null;
                }
            }
            cts.Dispose();
        }
    }

    // Null: the attempt failed and was reported.
    private async Task<ISocket?> OpenSocket(int epoch, string? jwt, CancellationToken ct)
    {
        using var timeout = new CancellationTokenSource(_deps.UpgradeTimeout, _deps.Time);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, timeout.Token);
        try
        {
            switch (await _deps.Sockets.ConnectAsync(_config.PipelineUrl, jwt, linked.Token).ConfigureAwait(false))
            {
                case Outcome<ISocket>.Ok opened:
                    return opened.Value;
                case Outcome<ISocket>.Failed failed:
                    Fail(epoch, failed.Failure);
                    break;
                default:
                    throw new InvalidOperationException("Outcome is a closed hierarchy");
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            Fail(epoch, new Failure.Upgrade(null));
        }
        return null;
    }

    // Failed: the exchange failed and was reported. The core says whether to exchange; the token itself stays here.
    private async Task<(string? Value, bool Failed)> CurrentJwt(Output.Connect connect, CancellationToken ct)
    {
        if (_deps.Exchange is not { } exchange)
        {
            return (null, false);
        }
        if (!connect.Exchange)
        {
            lock (_lock)
            {
                return (_token!.Jwt, false);
            }
        }
        switch (await exchange.ExchangeAsync(ct).ConfigureAwait(false))
        {
            case Outcome<Token>.Failed failed:
                Fail(connect.Epoch, failed.Failure);
                return (null, true);
            case Outcome<Token>.Ok exchanged:
                lock (_lock)
                {
                    Apply(new Input.Exchanged(connect.Epoch, exchanged.Value.ExpiresAt));
                    // Only a token the core took is the one its expiry describes.
                    if (_state.TokenExpiresAt == exchanged.Value.ExpiresAt && _state.Epoch == connect.Epoch)
                    {
                        _token = exchanged.Value;
                    }
                }
                return (exchanged.Value.Jwt, false);
            default:
                throw new InvalidOperationException("Outcome is a closed hierarchy");
        }
    }

    // The core drops a failure from an epoch that was replaced, so a late report from an old socket is harmless.
    private void Fail(int epoch, Failure failure)
    {
        lock (_lock)
        {
            Apply(new Input.Failed(epoch, failure));
        }
    }

    // The core accepts the link or not (Output.Accept marks it); the caller closes one it did not accept.
    private void Attach(Link link)
    {
        lock (_lock)
        {
            _opening = link;
            try
            {
                Apply(new Input.Opened(link.Epoch));
            }
            finally
            {
                _opening = null;
            }
        }
    }

    private void RetireLink(bool graceful)
    {
        DisposeOutsideLock(_uploads.TakeAll());
        if (_link is not { } link)
        {
            return;
        }
        _link = null;
        // A graceful retire lets quit go out before the socket closes, but only for so long: a server that
        // stopped reading would otherwise hold Close forever.
        link.CancelRead();
        link.Outbox.Writer.TryComplete();
        if (graceful)
        {
            link.StartDrain(_deps.Time, _deps.DrainLimit);
        }
        else
        {
            link.CancelWrite();
        }
    }

    private async Task ReadLoop(Link link)
    {
        var ct = link.ReadCts.Token;
        try
        {
            while (true)
            {
                await AwaitDemand(ct).ConfigureAwait(false);
                lock (_lock)
                {
                    Apply(new Input.Reading(link.Epoch));
                }
                var inbound = await link.Socket.ReceiveAsync(ct).ConfigureAwait(false);
                switch (inbound)
                {
                    case Outcome<Frame>.Failed failed:
                        Fail(link.Epoch, failed.Failure);
                        return;
                    case Outcome<Frame>.Ok message:
                        Receive(link, message.Value);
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

    private void Receive(Link link, Frame frame)
    {
        var decoded = FrameCodec.Decode(frame);
        lock (_lock)
        {
            switch (decoded)
            {
                case Decoded.Ok ok:
                    Apply(new Input.Received(link.Epoch, ok.Message));
                    break;
                case Malformed malformed:
                    Apply(new Input.Malformed(link.Epoch, malformed.Reason));
                    break;
            }
        }
    }

    private async Task WriteLoop(Link link)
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
            Fail(link.Epoch, new Failure.SocketClosed(null, null));
        }
        finally
        {
            await link.Socket.DisposeAsync().ConfigureAwait(false);
            link.Release();
        }
    }

    // A timer the core cancelled can still reach this lock: its id is gone from the dictionary, and the core ignores it too.
    private async Task RunTimer(int id, Task wait)
    {
        await wait.ConfigureAwait(false);
        lock (_lock)
        {
            if (_timers.Remove(id, out var fired))
            {
                fired.Dispose();
                try
                {
                    Apply(new Input.Elapsed(id));
                }
                catch (Exception) when (!_lifetime.IsCancellationRequested)
                {
                    // The step may have moved on (a new epoch) before an output threw, so the epoch is read here, under
                    // the lock Apply held, and the failure lands on the state the throw left behind. A timer belongs to no socket.
                    Apply(new Input.Failed(_state.Epoch, new Failure.Unexpected()));
                }
            }
        }
    }

    private async Task ReadUpload(Output.ReadUpload read)
    {
        if (ReaderFor(read) is not { } reader)
        {
            return;
        }
        try
        {
            var (data, last) = await reader.ReadAsync(read.Count, read.Whole, _lifetime.Token).ConfigureAwait(false);
            lock (_lock)
            {
                if (last || read.Whole)
                {
                    DisposeOutsideLock(_uploads.Take(read.Token, reader));
                }
                // The core drops the answer to a read for a socket that has been replaced.
                Apply(new Input.UploadRead(read.Epoch, read.Id, read.Token, read.Member, data, last || read.Whole));
            }
        }
        catch (Exception) when (_lifetime.IsCancellationRequested)
        {
            // The Pipeline closed: the read is moot, whatever ended it (its cancellation, or its reader disposed).
        }
        catch (Exception e)
        {
            // The caller's stream threw: whatever it threw, including its own cancellation and timeouts. The core drops
            // the report when the read is stale; the stream closes either way.
            lock (_lock)
            {
                DisposeOutsideLock(_uploads.Take(read.Token, reader));
                Apply(new Input.UploadFailed(read.Epoch, read.Id, read.Token, e));
            }
        }
    }

    // Null: the read is for a socket that is gone, or no upload task waits for it any more (its Job ended), and
    // nothing is opened for it. The Job can still end after this returns and before the read runs: the reader is
    // disposed then, and its read fails without calling the caller's stream factory (see UploadReader).
    private UploadReader? ReaderFor(Output.ReadUpload read)
    {
        lock (_lock)
        {
            if (read.Epoch != _state.Epoch || _state.Phase != Phase.Open
                || !_state.Uploads.Any(t => t.Id == read.Id && t.Token == read.Token))
            {
                return null;
            }
            return _uploads.For(read);
        }
    }

    // Always under _lock. The caller's stream runs code in Dispose, so it never runs inside the lock.
    private void DisposeOutsideLock(List<UploadReader> readers)
    {
        if (readers.Count > 0)
        {
            Spawn(() =>
            {
                readers.ForEach(reader => reader.Dispose());
                return Task.CompletedTask;
            }, epoch: null);
        }
    }

    // Starts background work that CloseAsync waits for. Always under _lock, but the work never runs inside it.
    // Epoch is the one the object that produced the work carries (its Connect, Link or ReadUpload), so a bug the work
    // throws late is not the next socket's failure. A timer belongs to no socket and reports its own failures (RunTimer),
    // so it passes null and never reaches the fallback here.
    private void Spawn(Func<Task> work, int? epoch)
    {
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task? task = null;
        task = Task.Run(async () =>
        {
            await start.Task.ConfigureAwait(false);
            try
            {
                await work().ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception) when (!_lifetime.IsCancellationRequested)
            {
                // A bug in a transport or a stream must not leave the Pipeline waiting on work that died.
                lock (_lock)
                {
                    Apply(new Input.Failed(epoch ?? _state.Epoch, new Failure.Unexpected()));
                }
            }
            finally
            {
                lock (_lock)
                {
                    _tasks.Remove(task!);
                }
            }
        });
        _tasks.Add(task);
        start.SetResult();
    }
}
