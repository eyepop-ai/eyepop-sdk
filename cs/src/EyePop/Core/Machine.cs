using System.Collections.Immutable;
using System.Text.Json.Nodes;
using EyePop.Protocol;

namespace EyePop.Core;

/// <summary>
/// The Pipeline's decisions as one pure function: the failure table, backoff, the token, liveness and what is stale.
/// It holds the pop, the open sources, upload credit, the timers it armed and what status() reports; it sends
/// nothing, reads nothing and has no clock. The shell applies the outputs in order.
/// </summary>
internal static partial class Machine
{
    public static (State State, IReadOnlyList<Output> Outputs) Step(State state, Input input, Moment moment)
    {
        var outputs = new List<Output>();
        if (input is Input.Bound bound && bound.Epoch != state.Epoch)
        {
            return (state, outputs);
        }
        if (state.Phase == Phase.Closed)
        {
            return (WithLastError(RefuseAfterClose(state, input, outputs), outputs), outputs);
        }
        var next = input switch
        {
            Input.SetPop i => Issue(state, id => new SetPop(id, i.Pop), moment, outputs),
            Input.GetGraph i => Issue(state, id => new GetGraph(id, i.Format, i.Verbose), moment, outputs),
            Input.Ping => Issue(state, id => new Ping(id), moment, outputs),
            Input.SetSource i => OpenSource(state, i.Source, moment, outputs),
            Input.StopSource i => Stop(state, i.Id, moment, outputs),
            Input.Quit => Close(state, outputs),
            Input.Reading when state.Phase == Phase.Open => Listen(state, moment, outputs),
            Input.Received i when state.Phase == Phase.Open => Receive(Heard(state), i.Message, moment, outputs),
            Input.Failed i when state.Phase is Phase.Open or Phase.Connecting => Fail(state, i.Failure, moment, outputs),
            Input.Malformed i when state.Phase == Phase.Open => Heard(state) with { Malformed = state.Malformed + 1, LastMalformed = i.Reason },
            Input.Exchanged i when state.Phase == Phase.Connecting => state with { TokenExpiresAt = i.ExpiresAt, ExchangeOwed = false },
            Input.Opened when state.Phase == Phase.Connecting => Open(state, moment, outputs),
            Input.Elapsed i => Elapse(state, i.TimerId, moment, outputs),
            Input.UploadRead i when state.Phase == Phase.Open => ReadUploaded(state, i, outputs),
            Input.UploadFailed i when state.Phase == Phase.Open => UploadBroke(state, i, moment, outputs),
            // Not for the phase the Pipeline is in (a message after its socket closed, an Opened nobody waits for): nothing to decide.
            _ => state,
        };
        return (WithLastError(AfterStep(state, next, moment, outputs), outputs), outputs);
    }

    // The last error among the outputs is what the Pipeline reports as its last one. A reconnect and a Terminate record their cause
    // themselves, since no output may carry it when no source is open.
    private static State WithLastError(State state, List<Output> outputs)
    {
        var error = outputs
            .Select(o => o switch
            {
                Output.Deliver { Message: Reconnecting r } => r.Cause,
                Output.CloseJob { Error: EyePopException e, FromCaller: false } => e,
                Output.CommandFailed f => f.Error,
                _ => null,
            })
            .LastOrDefault(e => e is not null);
        return error is null ? state : state with { LastError = error };
    }

    // close() is final: later commands fail with closed instead of vanishing.
    private static State RefuseAfterClose(State state, Input input, List<Output> outputs)
    {
        var closed = new EyePopException(ErrorKind.Closed, "the pipeline was closed");
        switch (input)
        {
            case Input.SetPop or Input.GetGraph or Input.Ping:
                var (command, s) = NewId(state);
                outputs.Add(new Output.Issued(command));
                outputs.Add(new Output.CommandFailed(command, closed));
                return s;
            case Input.SetSource:
                var (job, t) = NewId(state);
                outputs.Add(new Output.Issued(job));
                outputs.Add(new Output.CloseJob(job, closed));
                return t;
            default:
                return state;
        }
    }

    private static State Issue(State state, Func<string, Command> build, Moment moment, List<Output> outputs)
    {
        var (id, s) = NewId(state);
        outputs.Add(new Output.Issued(id));
        var command = build(id);
        if (s.PopError is { } popError && command is not SetPop)
        {
            outputs.Add(new Output.CommandFailed(id, popError));
            return s;
        }
        s = s with { Pending = s.Pending.Add(new PendingCommand(id, command, false)) };
        if (command is SetPop)
        {
            s = s with { PopError = null };
        }
        return Dispatch(s, command, moment, outputs);
    }

    private static State OpenSource(State state, Source source, Moment moment, List<Output> outputs)
    {
        var (id, s) = NewId(state);
        outputs.Add(new Output.Issued(id));
        if (s.PopError is { } popError)
        {
            outputs.Add(new Output.CloseJob(id, popError));
            return s;
        }
        var open = new OpenSource(id, source);
        // The server drops what it queued when a preempting source arrives, and the waiting sources are all the SDK has of its own.
        // Only the ones set before it end, and only once: a resend of the source does not.
        if (source.Options.Preempt)
        {
            s = Preempt(s, outputs);
        }
        // A source set while others wait comes after them, so it is not sent; a preempting one goes first.
        else if (!s.Waiting.IsEmpty)
        {
            if (s.Waiting.Count >= s.Settings.WaitingLimit)
            {
                outputs.Add(new Output.CloseJob(id, QueueFull));
                return s;
            }
            return Enqueue(s with { Sources = s.Sources.Add(open) }, open, s.Waiting.Count, moment, outputs);
        }
        s = s with { Sources = s.Sources.Add(open) };
        return s.Phase switch
        {
            Phase.Open => Start(s, open, outputs),
            Phase.Idle => Connect(s, moment, outputs),
            _ => s,
        };
    }

    private static State Stop(State state, string id, Moment moment, List<Output> outputs)
    {
        if (state.Sources.FirstOrDefault(x => x.Id == id) is not { Cancelled: false } source)
        {
            return state;
        }
        var cancelled = source with { Cancelled = true };
        state = state with { Sources = state.Sources.Replace(source, cancelled) };
        // Its stream failed and it is stopping already: the cancel only changes how its Job ends.
        return source.Stopping ? state : StopOnWire(state, cancelled, moment, outputs);
    }

    // The source is marked (cancelled, or its stream failed) in the state already.
    private static State StopOnWire(State state, OpenSource source, Moment moment, List<Output> outputs)
    {
        // A whole read still holds its header: its setSource was never sent, so the server does not know the source.
        var unsent = state.Uploads.Any(t => t.Id == source.Id && t.Header is not null);
        // A waiting source is not on the server, except the head while it is being sent.
        var waiting = state.Waiting.Any(w => w.Id == source.Id) && state.Probe != source.Id;
        if (state.Phase == Phase.Open && !source.AwaitingResend && !unsent && !waiting)
        {
            outputs.Add(new Output.Send(FrameCodec.Encode(new StopSource(source.Id))));
            return RemoveUploads(state, source.Id, outputs);
        }
        // The server has no such source right now (or has not seen it yet), so it will never answer with an end. A source that waited out
        // a resend delay left the healthy clock stopped; it was in effect sent now.
        return EndStopped(source.AwaitingResend ? state with { HealthySince = moment.Elapsed } : state, source, outputs);
    }

    private static State EndStopped(State state, OpenSource source, List<Output> outputs)
    {
        EndJob(source, null, outputs);
        return Without(state, source, outputs);
    }

    private static State Close(State state, List<Output> outputs)
    {
        if (state.Phase == Phase.Open)
        {
            var (id, s) = NewId(state);
            outputs.Add(new Output.Send(FrameCodec.Encode(new Quit(id))));
            state = s;
        }
        var closed = new EyePopException(ErrorKind.Closed, "the pipeline was closed");
        foreach (var source in state.Sources)
        {
            CloseJob(source, null, outputs);
        }
        FailPending(state, closed, outputs);
        return GoIdle(state, Phase.Closed, socketFailed: false, outputs);
    }

    private static State Dispatch(State state, Command command, Moment moment, List<Output> outputs)
    {
        switch (state.Phase)
        {
            case Phase.Open:
                outputs.Add(new Output.Send(FrameCodec.Encode(command)));
                return state;
            case Phase.Idle:
                return Connect(state, moment, outputs);
            default:
                return state;
        }
    }

    private static State Connect(State state, Moment moment, List<Output> outputs)
    {
        return EmitConnect(state with { ReconnectingSince = moment.Elapsed, AfterFailure = false, Attempt = 0, HealthySince = null, UpgradeRetried = false }, moment, outputs);
    }

    private static State EmitConnect(State state, Moment moment, List<Output> outputs)
    {
        var exchange = state.ExchangeOwed || state.TokenExpiresAt is not { } expires || expires - moment.Now < state.Settings.TokenMargin;
        outputs.Add(new Output.Connect(state.Epoch + 1, exchange));
        return state with { Phase = Phase.Connecting, Epoch = state.Epoch + 1 };
    }

    private static (string Id, State State) NewId(State state) => (state.NextId.ToString(), state with { NextId = state.NextId + 1 });

    private static SetSource ToCommand(string id, Source source)
    {
        var o = source.Options;
        var command = new SetSource(id, Params: o.Params, Fps: o.Fps, Roi: o.Roi, Camera: o.Camera, Live: o.Live ? true : null, Mode: o.Preempt ? SetSourceMode.Preempt : null);
        return source.Media switch
        {
            Media.Url url => command with { Url = url.Address },
            Media.Asset asset => command with { AssetUuid = asset.AssetUuid },
            Media.Upload upload => command with { Upload = new SetSourceUpload(upload.ContentType) },
            Media.Group group => command with { Group = group.Members.Select(ToGroupMember).ToList() },
            _ => throw new InvalidOperationException("Media is a closed hierarchy"),
        };
    }

    private static GroupMember ToGroupMember(Media.Member member) => member switch
    {
        Media.Url url => new GroupMemberUrl(url.Address),
        Media.Upload upload => new GroupMemberUpload(new GroupMemberUploadUpload(upload.ContentType, upload.Content.Length)),
        _ => throw new InvalidOperationException("Member is a closed hierarchy"),
    };

    private static State Receive(State state, IMessage message, Moment moment, List<Output> outputs)
    {
        switch (message)
        {
            case Result r:
                return Answer(state, r.Id, r.ToJson(), moment, outputs);
            case Pong p:
                return Answer(state, p.Id, p.ToJson(), moment, outputs);
            case Send send:
                return AddCredit(state, send.Id, send.Member, send.Credit, outputs);
            case Credit credit:
                return AddCredit(state, credit.Id, credit.Member, credit.Bytes, outputs);
            case End end:
                return Ended(state, end, moment, outputs);
            case JobMessage job:
                var jobId = JobId(job);
                if (OpenJob(state, jobId) is { } target)
                {
                    outputs.Add(new Output.Deliver(jobId, job));
                    // Anything the server says about a source means it took it.
                    return SourceTaken(state, jobId, moment, outputs);
                }
                return state;
            case ErrorMessage error:
                return Refused(state, error, moment, outputs);
            default:
                return state;
        }
    }

    // The throw is for a variant added to the schema and not here; MachineTests checks every generated one is handled, so it fails the tests, not a Pipeline.
    internal static string JobId(JobMessage message) => message switch
    {
        Start m => m.Id,
        PredictionMessage m => m.Id,
        Dropped m => m.Id,
        Usage m => m.Id,
        End m => m.Id,
        _ => throw new InvalidOperationException($"JobMessage {message.GetType().Name} has no source id"),
    };

    private static OpenSource? OpenJob(State state, string id) =>
        state.Sources.FirstOrDefault(s => s.Id == id && !s.AwaitingResend);

    private static State Answer(State state, string id, JsonNode answer, Moment moment, List<Output> outputs)
    {
        if (state.Pending.FirstOrDefault(p => p.Id == id) is not { } pending)
        {
            return SourceTaken(state, id, moment, outputs);
        }
        var s = state with { Pending = state.Pending.Remove(pending) };
        if (pending.Command is SetPop setPop)
        {
            s = s with { Pop = setPop.Pop };
        }
        if (!pending.SentByReconnect)
        {
            outputs.Add(new Output.Completed(id, answer));
        }
        return s;
    }

    private static State Ended(State state, End end, Moment moment, List<Output> outputs)
    {
        if (OpenJob(state, end.Id) is not { } source)
        {
            return state;
        }
        // A live source that ends this way is a stream that stopped, not a result: it starts again.
        if (source.Source.Options.Live && !source.Stopping && end.Reason is EndReason.Eos or EndReason.Error)
        {
            return ScheduleResend(state, source, moment, outputs);
        }
        // A source the caller stopped, or whose stream failed, ends stopped whatever reason the server gives.
        if (source.Stopping)
        {
            return EndStopped(state, source, outputs);
        }
        outputs.Add(new Output.Deliver(end.Id, end));
        CloseJob(source, null, outputs);
        return Without(state, source, outputs);
    }

    private static State Refused(State state, ErrorMessage error, Moment moment, List<Output> outputs)
    {
        var rejected = new EyePopException(ErrorKind.CommandRejected, "the server refused the command", error: error.Error);
        if (state.Pending.FirstOrDefault(p => p.Id == error.Id) is { } pending)
        {
            var s = state with { Pending = state.Pending.Remove(pending) };
            if (pending.SentByReconnect)
            {
                return StopForPop(s, rejected, socketFailed: false, outputs);
            }
            outputs.Add(new Output.CommandFailed(pending.Id, rejected));
            return pending.Command is SetPop ? NoPopApplied(s, rejected) : s;
        }
        if (error.Id is { } errorId && OpenJob(state, errorId) is { } source)
        {
            if (source.Stopping)
            {
                return EndStopped(state, source, outputs);
            }
            if (error.Error == "queue_full" && !source.Source.Options.Preempt)
            {
                return Refuse(state, source, moment, outputs);
            }
            if (error.Error == "overloaded")
            {
                // A waiting source is on the wire only as the probe: any other answer for it is not one to a send, and a resend for it would be sent twice.
                if (state.Probe != errorId && state.Waiting.Any(w => w.Id == errorId))
                {
                    return state;
                }
                // The server keeps refusing a finite source: after the give-up window the caller learns why.
                if (!source.Source.Options.Live && moment.Elapsed - SeriesStart(state, moment) >= state.Settings.GiveUpDuration)
                {
                    CloseJob(source, rejected, outputs);
                    return Without(state, source, outputs);
                }
                return ScheduleResend(state, source, moment, outputs);
            }
            CloseJob(source, rejected, outputs);
            return Without(state, source, outputs);
        }
        return state with { LastError = rejected };
    }

    private static State Without(State state, OpenSource source, List<Output> outputs)
    {
        var s = CancelTimer(
            state with
            {
                Sources = state.Sources.Remove(source),
                Waiting = state.Waiting.RemoveAll(w => w.Id == source.Id),
                Probe = state.Probe == source.Id ? null : state.Probe,
            },
            new TimerKind.Resend(source.Id),
            outputs);
        // Nothing left to send: the timer of the waiting list has no head to try.
        return RemoveUploads(s.Waiting.IsEmpty ? CancelTimer(s with { WaitAttempt = 0 }, new TimerKind.Waiting(), outputs) : s, source.Id, outputs);
    }

    private static State ScheduleResend(State state, OpenSource source, Moment moment, List<Output> outputs)
    {
        var series = SeriesStart(state, moment);
        var (s, delay) = NextBackoff(state, moment);
        s = Arm(s, delay, new TimerKind.Resend(source.Id), outputs);
        return RemoveUploads(
            s with { ReconnectingSince = series, Sources = s.Sources.Replace(source, source with { AwaitingResend = true, SentAgain = false }) },
            source.Id,
            outputs);
    }

    private static State Resend(State state, string id, Moment moment, List<Output> outputs)
    {
        if (state.Sources.FirstOrDefault(s => s.Id == id && s.AwaitingResend) is not { } source)
        {
            return state;
        }
        // A waiting source is sent again as the probe, which has its own gate: marking it would make the head wait for an answer it is already waiting for.
        return Start(state with { HealthySince = moment.Elapsed }, source, outputs, again: !state.Waiting.Any(w => w.Id == id));
    }

    private static int CurrentAttempt(State state, Moment moment) =>
        state.Phase == Phase.Open && state.HealthySince is { } since && moment.Elapsed - since >= state.Settings.HealthyDuration
            ? 0
            : state.Attempt;

    private static TimeSpan SeriesStart(State state, Moment moment) =>
        CurrentAttempt(state, moment) == 0 ? moment.Elapsed : state.ReconnectingSince ?? moment.Elapsed;

    // The healthy time starts when the resend goes out, not while it waits out its delay.
    private static (State State, TimeSpan Delay) NextBackoff(State state, Moment moment)
    {
        var attempt = CurrentAttempt(state, moment);
        var delay = BackoffPolicy.Delay(attempt, moment.Random, state.Settings);
        return (state with { Attempt = attempt + 1, HealthySince = null }, delay);
    }

    private static State Fail(State state, Failure failure, Moment moment, List<Output> outputs)
    {
        var verdict = Supervision.Classify(
            failure,
            popPending: state.Pending.Any(p => p.Command is SetPop),
            state.UpgradeRetried,
            hasWork: state.Sources.Count > 0 || state.Pending.Count > 0);
        switch (verdict)
        {
            case Verdict.Idle:
                state = CancelTimers(state, outputs);
                outputs.Add(new Output.GoIdle(SocketFailed: true));
                return state with { Phase = Phase.Idle, Uploads = ImmutableList<UploadTask>.Empty };
            case Verdict.Terminal terminal:
                return Terminate(state, terminal.Cause, socketFailed: true, outputs);
            case Verdict.PopStopped stopped:
                return state.Pending.FirstOrDefault(p => p.Command is SetPop) is { SentByReconnect: true }
                    ? StopForPop(state, stopped.Cause, socketFailed: true, outputs)
                    : Reconnect(FailPendingPop(state, stopped.Cause, outputs), new Verdict.Retry(stopped.Cause), moment, outputs);
            case Verdict.Retry retry:
                return Reconnect(state, retry, moment, outputs);
            default:
                return state;
        }
    }

    private static State FailPendingPop(State state, EyePopException cause, List<Output> outputs)
    {
        var pending = state.Pending.First(p => p.Command is SetPop);
        outputs.Add(new Output.CommandFailed(pending.Id, cause));
        return NoPopApplied(state with { Pending = state.Pending.Remove(pending) }, cause);
    }

    // A setPop that fails while no pop ever applied leaves nothing to fall back on: other commands fail until one works.
    private static State NoPopApplied(State state, EyePopException cause) =>
        state.Pop is null ? state with { PopError = cause } : state;

    // The pop a reconnect sent failed, and sending it again would fail the same way.
    private static State StopForPop(State state, EyePopException cause, bool socketFailed, List<Output> outputs) =>
        Terminate(state with { Pop = null, PopError = cause }, cause, socketFailed, outputs);

    // How a Job ends is decided here and nowhere else: the caller's cancel wins (no error, whatever else happens), then
    // the failure of the caller's own upload stream, then the cause.
    private static void CloseJob(OpenSource source, EyePopException? cause, List<Output> outputs)
    {
        var fromCaller = !source.Cancelled && source.StreamFailure is not null;
        outputs.Add(new Output.CloseJob(source.Id, source.Cancelled ? null : source.StreamFailure ?? cause, fromCaller));
    }

    // A source that stopped because the caller asked, or because its stream failed, ends with end reason stopped.
    private static void EndJob(OpenSource source, EyePopException? cause, List<Output> outputs)
    {
        if (source.Stopping)
        {
            outputs.Add(new Output.Deliver(source.Id, new End(source.Id, EndReason.Stopped)));
        }
        CloseJob(source, cause, outputs);
    }

    private static State Terminate(State state, EyePopException cause, bool socketFailed, List<Output> outputs)
    {
        foreach (var source in state.Sources)
        {
            EndJob(source, cause, outputs);
        }
        FailPending(state, cause, outputs);
        return GoIdle(state with { LastError = cause }, Phase.Idle, socketFailed, outputs);
    }

    // A command a reconnect sent for the pop has no caller waiting for it.
    private static void FailPending(State state, EyePopException cause, List<Output> outputs)
    {
        foreach (var pending in state.Pending.Where(p => !p.SentByReconnect))
        {
            outputs.Add(new Output.CommandFailed(pending.Id, cause));
        }
    }

    // Drops everything the state holds for a socket and the work queued on it. Also abandons a connect that is waiting out its delay.
    private static State GoIdle(State state, Phase phase, bool socketFailed, List<Output> outputs)
    {
        state = CancelTimers(state, outputs);
        outputs.Add(new Output.GoIdle(socketFailed));
        return state with
        {
            Phase = phase,
            Sources = ImmutableList<OpenSource>.Empty,
            Waiting = ImmutableList<Waiter>.Empty,
            Probe = null,
            WaitAttempt = 0,
            Pending = ImmutableList<PendingCommand>.Empty,
            Uploads = ImmutableList<UploadTask>.Empty,
        };
    }

    private static State Reconnect(State state, Verdict.Retry retry, Moment moment, List<Output> outputs)
    {
        var since = state.Phase == Phase.Open ? SeriesStart(state, moment) : state.ReconnectingSince ?? moment.Elapsed;
        var attempt = CurrentAttempt(state, moment);
        var delay = BackoffPolicy.Reconnect(attempt, moment.Random, retry.Floor, retry.Immediate, state.Settings);
        var s = state with
        {
            Phase = Phase.Connecting,
            Attempt = attempt + 1,
            ReconnectingSince = since,
            AfterFailure = true,
            UpgradeRetried = state.UpgradeRetried || retry.UpgradeRetry,
            ExchangeOwed = state.ExchangeOwed || retry.ForceExchange,
            Uploads = ImmutableList<UploadTask>.Empty,
            Probe = null,
        };

        var gaveUp = moment.Elapsed - since >= s.Settings.GiveUpDuration;
        if (gaveUp && s.Sources.All(x => !x.Source.Options.Live))
        {
            return Terminate(s, retry.Cause, socketFailed: true, outputs);
        }
        s = CancelTimers(s with { Reconnects = s.Reconnects + 1, LastError = retry.Cause }, outputs);
        outputs.Add(new Output.CloseSocket());
        if (gaveUp)
        {
            foreach (var finite in s.Sources.Where(x => !x.Source.Options.Live))
            {
                EndJob(finite, retry.Cause, outputs);
            }
            s = s with
            {
                Sources = s.Sources.RemoveAll(x => !x.Source.Options.Live),
                Waiting = s.Waiting.RemoveAll(w => !s.Sources.Any(x => x.Id == w.Id && x.Source.Options.Live)),
            };
        }

        foreach (var source in s.Sources)
        {
            outputs.Add(new Output.Deliver(source.Id, new Reconnecting(retry.Cause, attempt + 1, delay)));
        }
        // A wait is a timer of its own, so closing, a command or a stale input meets a phase, not a half-sent connect.
        return delay > TimeSpan.Zero
            ? Arm(s with { Phase = Phase.BackingOff }, delay, new TimerKind.Backoff(), outputs)
            : EmitConnect(s, moment, outputs);
    }

    private static State Open(State state, Moment moment, List<Output> outputs)
    {
        outputs.Add(new Output.Accept(state.Epoch));
        var s = state with
        {
            Phase = Phase.Open,
            ListeningSince = null,
            Probed = false,
            HealthySince = moment.Elapsed,
            UpgradeRetried = false,
            Uploads = ImmutableList<UploadTask>.Empty,
            Pending = state.Pending.RemoveAll(p => p.SentByReconnect),
            Probe = null,
            WaitAttempt = 0,
            Waiting = state.Waiting.Select(w => w with { Returned = false }).ToImmutableList(),
        };
        if (s.Pop is { } pop)
        {
            var (id, withId) = NewId(s);
            var command = new SetPop(id, pop);
            s = withId with { Pending = withId.Pending.Insert(0, new PendingCommand(id, command, true)) };
        }
        foreach (var pending in s.Pending)
        {
            outputs.Add(new Output.Send(FrameCodec.Encode(pending.Command)));
        }
        foreach (var source in s.Sources)
        {
            // A stopping source ends here even when it waits (the head, cancelled while it was being sent). Any other waiting
            // source is not sent: the head goes after the sources sent again are answered.
            if (source.Stopping)
            {
                s = EndStopped(s, source, outputs);
            }
            else if (!s.Waiting.Any(w => w.Id == source.Id))
            {
                s = Start(s, source, outputs, again: true);
            }
        }
        // The wait bound counts the time spent reconnecting, like the give-up limit.
        s = TrySendHead(ExpireWaiting(s, moment, outputs), moment, outputs);
        if (s.AfterFailure)
        {
            foreach (var source in s.Sources) outputs.Add(new Output.Deliver(source.Id, new Reconnected()));
        }
        return s with { AfterFailure = false };
    }
}
