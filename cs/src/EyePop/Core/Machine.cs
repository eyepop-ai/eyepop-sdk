using System.Collections.Immutable;
using System.Text.Json.Nodes;
using EyePop.Protocol;

namespace EyePop.Core;

/// <summary>
/// The Pipeline's decisions as one pure function: the failure table, backoff, the token, liveness and what is stale.
/// It holds the pop, the open sources, upload credit, the timers it armed and what Status() reports; it sends
/// nothing, reads nothing and has no clock. The shell applies the outputs in order.
/// </summary>
internal static partial class Machine
{
    public static (State State, IReadOnlyList<Output> Outputs) Step(State state, Input input, Moment moment)
    {
        var step = new Step(state, ImmutableList<Output>.Empty);
        if (input is Input.Bound bound && bound.Epoch != state.Epoch)
        {
            return (state, step.Outputs);
        }
        if (state.Phase == Phase.Closed)
        {
            var refused = WithLastError(RefuseAfterClose(step, input));
            return (refused.State, refused.Outputs);
        }
        var next = input switch
        {
            Input.SetPop i => Issue(step, id => new SetPop(id, i.Pop), moment),
            Input.GetGraph i => Issue(step, id => new GetGraph(id, i.Format, i.Verbose), moment),
            Input.Ping => Issue(step, id => new Ping(id), moment),
            Input.SetSource i => OpenSource(step, i.Source, moment),
            Input.StopSource i => Stop(step, i.Id, moment),
            Input.Quit => Close(step),
            Input.Reading when state.Phase == Phase.Open => Listen(step, moment),
            Input.Received i when state.Phase == Phase.Open => Receive(step.With(Heard(state)), i.Message, moment),
            Input.Failed i when state.Phase is Phase.Open or Phase.Connecting => Fail(step, i.Failure, moment),
            Input.Malformed i when state.Phase == Phase.Open => step.With(Heard(state) with { Diagnostics = state.Diagnostics.FrameSkipped(i.Reason) }),
            Input.Exchanged i when state.Phase == Phase.Connecting => step.With(state with { Credential = state.Credential.Exchanged(i.ExpiresAt) }),
            Input.Opened when state.Phase == Phase.Connecting => Open(step, moment),
            Input.Elapsed i => Elapse(step, i.TimerId, moment),
            Input.UploadRead i when state.Phase == Phase.Open => ReadUploaded(step, i),
            Input.UploadFailed i when state.Phase == Phase.Open => UploadBroke(step, i, moment),
            // Not for the phase the Pipeline is in (a message after its socket closed, an Opened nobody waits for): nothing to decide.
            _ => step,
        };
        var done = WithLastError(AfterStep(state, next, moment));
        return (done.State, done.Outputs);
    }

    // The last error among the outputs is what the Pipeline reports as its last one. A reconnect and a Terminate record their cause
    // themselves, since no output may carry it when no source is open.
    private static Step WithLastError(Step step)
    {
        var error = step.Outputs
            .Select(o => o switch
            {
                Output.Deliver { Message: Reconnecting r } => r.Cause,
                Output.CloseJob { Error: EyePopException e, FromCaller: false } => e,
                Output.CommandFailed f => f.Error,
                _ => null,
            })
            .LastOrDefault(e => e is not null);
        return error is null ? step : step.With(step.State with { Diagnostics = step.State.Diagnostics.Failed(error) });
    }

    // close() is final: later commands fail with closed instead of vanishing.
    private static Step RefuseAfterClose(Step step, Input input)
    {
        var closed = new EyePopException(ErrorKind.Closed, "the pipeline was closed");
        switch (input)
        {
            case Input.SetPop or Input.GetGraph or Input.Ping:
                var (command, s) = NewId(step.State);
                return step.With(s).Emit(new Output.Issued(command)).Emit(new Output.CommandFailed(command, closed));
            case Input.SetSource:
                var (job, t) = NewId(step.State);
                return step.With(t).Emit(new Output.Issued(job)).Emit(new Output.CloseJob(job, closed));
            default:
                return step;
        }
    }

    private static Step Issue(Step step, Func<string, Command> build, Moment moment)
    {
        var (id, s) = NewId(step.State);
        var issued = step.With(s).Emit(new Output.Issued(id));
        var command = build(id);
        if (s.PopError is { } popError && command is not SetPop)
        {
            return issued.Emit(new Output.CommandFailed(id, popError));
        }
        s = s with { Pending = s.Pending.Add(new PendingCommand(id, command, false)) };
        if (command is SetPop)
        {
            s = s with { PopError = null };
        }
        return Dispatch(issued.With(s), command, moment);
    }

    private static Step OpenSource(Step step, Source source, Moment moment)
    {
        var (id, s) = NewId(step.State);
        var issued = step.With(s).Emit(new Output.Issued(id));
        if (s.PopError is { } popError)
        {
            return issued.Emit(new Output.CloseJob(id, popError));
        }
        var open = new OpenSource(id, source);
        var ready = issued;
        // The server drops what it queued when a preempting source arrives, and the waiting sources are all the SDK has of its own.
        // Only the ones set before it end, and only once: a resend of the source does not.
        if (source.Options.Preempt)
        {
            ready = Preempt(issued);
        }
        // A source set while others wait comes after them, so it is not sent; a preempting one goes first.
        else if (!s.Waiting.IsEmpty)
        {
            if (s.Waiting.Count >= s.Settings.WaitingLimit)
            {
                return issued.Emit(new Output.CloseJob(id, QueueFull));
            }
            return Enqueue(issued.With(s with { Sources = s.Sources.Add(open) }), open, s.Waiting.Count, moment);
        }
        var withSource = ready.With(ready.State with { Sources = ready.State.Sources.Add(open) });
        return withSource.State.Phase switch
        {
            Phase.Open => Start(withSource, open),
            Phase.Idle => Connect(withSource, moment),
            _ => withSource,
        };
    }

    private static Step Stop(Step step, string id, Moment moment)
    {
        var state = step.State;
        if (state.Sources.FirstOrDefault(x => x.Id == id) is not { Stop: not StopCause.Cancelled } source)
        {
            return step;
        }
        var cancelled = source with { Stop = new StopCause.Cancelled() };
        var marked = step.With(state with { Sources = state.Sources.Replace(source, cancelled) });
        // Its stream failed and it is stopping already: the cancel only changes how its Job ends.
        return source.Stopping ? marked : StopOnWire(marked, cancelled, moment);
    }

    // The source is marked (cancelled, or its stream failed) in the state already.
    private static Step StopOnWire(Step step, OpenSource source, Moment moment)
    {
        var state = step.State;
        // A whole read still holds its header: its setSource was never sent, so the server does not know the source.
        var unsent = state.Uploads.Any(t => t.Id == source.Id && t.Header is not null);
        // A waiting source is not on the server, except the head while it is being sent.
        var waiting = state.Waiting.Contains(source.Id) && state.Waiting.Probe != source.Id;
        if (state.Phase == Phase.Open && source.Send != SendState.AwaitingResend && !unsent && !waiting)
        {
            return RemoveUploads(step.Emit(new Output.Send(FrameCodec.Encode(new StopSource(source.Id)))), source.Id);
        }
        // The server has no such source right now (or has not seen it yet), so it will never answer with an end. A source that waited out
        // a resend delay left the healthy clock stopped; it was in effect sent now.
        return EndStopped(source.Send == SendState.AwaitingResend ? step.With(state with { Series = state.Series with { HealthySince = moment.Elapsed } }) : step, source);
    }

    private static Step EndStopped(Step step, OpenSource source) =>
        Without(EndJob(step, source, null), source);

    private static Step Close(Step step)
    {
        var quitting = step;
        if (step.State.Phase == Phase.Open)
        {
            var (id, s) = NewId(step.State);
            quitting = step.With(s).Emit(new Output.Send(FrameCodec.Encode(new Quit(id))));
        }
        var closed = new EyePopException(ErrorKind.Closed, "the pipeline was closed");
        var closing = quitting.State.Sources.Aggregate(quitting, (acc, source) => CloseJob(acc, source, null));
        return GoIdle(FailPending(closing, closed), Phase.Closed, socketFailed: false);
    }

    private static Step Dispatch(Step step, Command command, Moment moment)
    {
        switch (step.State.Phase)
        {
            case Phase.Open:
                return step.Emit(new Output.Send(FrameCodec.Encode(command)));
            case Phase.Idle:
                return Connect(step, moment);
            default:
                return step;
        }
    }

    private static Step Connect(Step step, Moment moment) =>
        EmitConnect(step.With(step.State with { Series = ReconnectSeries.Begin(moment.Elapsed) }), moment);

    private static Step EmitConnect(Step step, Moment moment)
    {
        var state = step.State;
        var exchange = state.Credential.MustExchange(moment.Now, state.Settings.TokenMargin);
        return step
            .Emit(new Output.Connect(state.Epoch + 1, exchange))
            .With(state with { Phase = Phase.Connecting, Epoch = state.Epoch + 1 });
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
        // A group goes as a text setSource with chunked members, and the server takes bytes only on a combined group's member.
        Media.Upload upload => new GroupMemberUpload(new GroupMemberUploadUpload(upload.ContentType)),
        _ => throw new InvalidOperationException("Member is a closed hierarchy"),
    };

    private static Step Receive(Step step, IMessage message, Moment moment)
    {
        switch (message)
        {
            case Result r:
                return Answer(step, r.Id, r.ToJson(), moment);
            case Pong p:
                return Answer(step, p.Id, p.ToJson(), moment);
            case Send send:
                return AddCredit(step, send.Id, send.Member, send.Credit);
            case Credit credit:
                return AddCredit(step, credit.Id, credit.Member, credit.Bytes);
            case End end:
                return Ended(step, end, moment);
            case JobMessage job:
                var jobId = JobId(job);
                if (OpenJob(step.State, jobId) is not null)
                {
                    // Anything the server says about a source means it took it.
                    return SourceTaken(step.Emit(new Output.Deliver(jobId, job)), jobId, moment);
                }
                return step;
            case ErrorMessage error:
                return Refused(step, error, moment);
            default:
                return step;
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
        state.Sources.FirstOrDefault(s => s.Id == id && s.Send != SendState.AwaitingResend);

    private static Step Answer(Step step, string id, JsonNode answer, Moment moment)
    {
        var state = step.State;
        if (state.Pending.FirstOrDefault(p => p.Id == id) is not { } pending)
        {
            return SourceTaken(step, id, moment);
        }
        var s = state with { Pending = state.Pending.Remove(pending) };
        if (pending.Command is SetPop setPop)
        {
            s = s with { Pop = setPop.Pop };
        }
        var answered = step.With(s);
        return pending.SentByReconnect ? answered : answered.Emit(new Output.Completed(id, answer));
    }

    private static Step Ended(Step step, End end, Moment moment)
    {
        if (OpenJob(step.State, end.Id) is not { } source)
        {
            return step;
        }
        // A live source that ends this way is a stream that stopped, not a result: it starts again.
        if (source.Source.Options.Live && !source.Stopping && end.Reason is EndReason.Eos or EndReason.Error)
        {
            return ScheduleResend(step, source, moment);
        }
        // A source the caller stopped, or whose stream failed, ends stopped whatever reason the server gives.
        if (source.Stopping)
        {
            return EndStopped(step, source);
        }
        return Without(CloseJob(step.Emit(new Output.Deliver(end.Id, end)), source, null), source);
    }

    private static Step Refused(Step step, ErrorMessage error, Moment moment)
    {
        var state = step.State;
        var rejected = new EyePopException(ErrorKind.CommandRejected, $"the server refused the command: {error.Message}", error: error.Error);
        if (state.Pending.FirstOrDefault(p => p.Id == error.Id) is { } pending)
        {
            var s = state with { Pending = state.Pending.Remove(pending) };
            if (pending.SentByReconnect)
            {
                return StopForPop(step.With(s), rejected, socketFailed: false);
            }
            var failed = step.Emit(new Output.CommandFailed(pending.Id, rejected));
            return failed.With(pending.Command is SetPop ? NoPopApplied(s, rejected) : s);
        }
        if (error.Id is { } errorId && OpenJob(state, errorId) is { } source)
        {
            if (source.Stopping)
            {
                return EndStopped(step, source);
            }
            if (error.Error == "queue_full" && !source.Source.Options.Preempt)
            {
                return Refuse(step, source, moment);
            }
            if (error.Error == "overloaded")
            {
                // A waiting source is on the wire only as the probe: any other answer for it is not one to a send, and a resend for it would be sent twice.
                if (state.Waiting.Probe != errorId && state.Waiting.Contains(errorId))
                {
                    return step;
                }
                // The server keeps refusing a finite source: after the give-up window the caller learns why.
                if (!source.Source.Options.Live && moment.Elapsed - SeriesStart(state, moment) >= state.Settings.GiveUpDuration)
                {
                    return Without(CloseJob(step, source, rejected), source);
                }
                return ScheduleResend(step, source, moment);
            }
            return Without(CloseJob(step, source, rejected), source);
        }
        return step.With(state with { Diagnostics = state.Diagnostics.Failed(rejected) });
    }

    private static Step Without(Step step, OpenSource source)
    {
        var state = step.State;
        var cancelled = CancelTimer(
            step.With(
                state with
                {
                    Sources = state.Sources.Remove(source),
                    Waiting = state.Waiting.Without(source.Id),
                }),
            new TimerKind.Resend(source.Id));
        // Nothing left to send: the timer of the waiting list has no head to try.
        var s = cancelled.State;
        return RemoveUploads(s.Waiting.IsEmpty ? CancelTimer(cancelled.With(s with { Waiting = s.Waiting.AttemptsReset() }), new TimerKind.Waiting()) : cancelled, source.Id);
    }

    private static Step ScheduleResend(Step step, OpenSource source, Moment moment)
    {
        var series = SeriesStart(step.State, moment);
        var (s, delay) = NextBackoff(step.State, moment);
        var armed = Arm(step.With(s), delay, new TimerKind.Resend(source.Id));
        var a = armed.State;
        return RemoveUploads(
            armed.With(a with { Series = a.Series with { ReconnectingSince = series }, Sources = a.Sources.Replace(source, source with { Send = SendState.AwaitingResend }) }),
            source.Id);
    }

    private static Step Resend(Step step, string id, Moment moment)
    {
        var state = step.State;
        if (state.Sources.FirstOrDefault(s => s.Id == id && s.Send == SendState.AwaitingResend) is not { } source)
        {
            return step;
        }
        // A waiting source is sent again as the probe, which has its own gate: marking it would make the head wait for an answer it is already waiting for.
        return Start(step.With(state with { Series = state.Series with { HealthySince = moment.Elapsed } }), source, again: !state.Waiting.Contains(id));
    }

    private static int CurrentAttempt(State state, Moment moment) =>
        state.Phase == Phase.Open && state.Series.HealthySince is { } since && moment.Elapsed - since >= state.Settings.HealthyDuration
            ? 0
            : state.Series.Attempt;

    private static TimeSpan SeriesStart(State state, Moment moment) =>
        CurrentAttempt(state, moment) == 0 ? moment.Elapsed : state.Series.ReconnectingSince ?? moment.Elapsed;

    // The healthy time starts when the resend goes out, not while it waits out its delay.
    private static (State State, TimeSpan Delay) NextBackoff(State state, Moment moment)
    {
        var attempt = CurrentAttempt(state, moment);
        var delay = BackoffPolicy.Delay(attempt, moment.Random, state.Settings);
        return (state with { Series = state.Series.Retried(attempt) }, delay);
    }

    private static Step Fail(Step step, Failure failure, Moment moment)
    {
        var state = step.State;
        var verdict = Supervision.Classify(
            failure,
            new Circumstances(
                PopPending: state.Pending.Any(p => p.Command is SetPop),
                UpgradeRetried: state.Series.UpgradeRetried,
                HasWork: state.Sources.Count > 0 || state.Pending.Count > 0));
        switch (verdict)
        {
            case Verdict.Idle:
                var idle = CancelTimers(step).Emit(new Output.GoIdle(SocketFailed: true));
                return idle.With(idle.State with { Phase = Phase.Idle, Uploads = ImmutableList<UploadTask>.Empty });
            case Verdict.Terminal terminal:
                return Terminate(step, terminal.Cause, socketFailed: true);
            case Verdict.PopStopped stopped:
                return state.Pending.FirstOrDefault(p => p.Command is SetPop) is { SentByReconnect: true }
                    ? StopForPop(step, stopped.Cause, socketFailed: true)
                    : RetryAfterBackoff(FailPendingPop(step, stopped.Cause), new Verdict.Retry(stopped.Cause), moment);
            case Verdict.Retry retry:
                return RetryAfterBackoff(step, retry, moment);
            case Verdict.RetryWithNewToken retry:
                return RetryWithNewToken(step, retry, moment);
            default:
                return step;
        }
    }

    private static Step FailPendingPop(Step step, EyePopException cause)
    {
        var state = step.State;
        var pending = state.Pending.First(p => p.Command is SetPop);
        return step
            .Emit(new Output.CommandFailed(pending.Id, cause))
            .With(NoPopApplied(state with { Pending = state.Pending.Remove(pending) }, cause));
    }

    // A setPop that fails while no pop ever applied leaves nothing to fall back on: other commands fail until one works.
    private static State NoPopApplied(State state, EyePopException cause) =>
        state.Pop is null ? state with { PopError = cause } : state;

    // The pop a reconnect sent failed, and sending it again would fail the same way.
    private static Step StopForPop(Step step, EyePopException cause, bool socketFailed) =>
        Terminate(step.With(step.State with { Pop = null, PopError = cause }), cause, socketFailed);

    // How a Job ends is decided here and nowhere else: the caller's cancel wins (no error, whatever else happens), then
    // the failure of the caller's own upload stream, then the cause.
    private static Step CloseJob(Step step, OpenSource source, EyePopException? cause)
    {
        return source.Stop switch
        {
            StopCause.Cancelled => step.Emit(new Output.CloseJob(source.Id, null)),
            StopCause.StreamFailed failed => step.Emit(new Output.CloseJob(source.Id, failed.Cause, FromCaller: true)),
            _ => step.Emit(new Output.CloseJob(source.Id, cause)),
        };
    }

    // A source that stopped because the caller asked, or because its stream failed, ends with end reason stopped.
    private static Step EndJob(Step step, OpenSource source, EyePopException? cause)
    {
        var delivered = source.Stopping ? step.Emit(new Output.Deliver(source.Id, new End(source.Id, EndReason.Stopped))) : step;
        return CloseJob(delivered, source, cause);
    }

    private static Step Terminate(Step step, EyePopException cause, bool socketFailed)
    {
        var ended = step.State.Sources.Aggregate(step, (acc, source) => EndJob(acc, source, cause));
        var failed = FailPending(ended, cause);
        return GoIdle(failed.With(failed.State with { Diagnostics = failed.State.Diagnostics.Failed(cause) }), Phase.Idle, socketFailed);
    }

    // A command a reconnect sent for the pop has no caller waiting for it.
    private static Step FailPending(Step step, EyePopException cause) =>
        step.State.Pending
            .Where(p => !p.SentByReconnect)
            .Aggregate(step, (acc, pending) => acc.Emit(new Output.CommandFailed(pending.Id, cause)));

    // Drops everything the state holds for a socket and the work queued on it. Also abandons a connect that is waiting out its delay.
    private static Step GoIdle(Step step, Phase phase, bool socketFailed)
    {
        var idle = CancelTimers(step).Emit(new Output.GoIdle(socketFailed));
        return idle.With(idle.State with
        {
            Phase = phase,
            Sources = ImmutableList<OpenSource>.Empty,
            Waiting = new WaitingList(),
            Pending = ImmutableList<PendingCommand>.Empty,
            Uploads = ImmutableList<UploadTask>.Empty,
        });
    }

    private static Step RetryAfterBackoff(Step step, Verdict.Retry retry, Moment moment) =>
        Reconnect(step, retry.Cause, moment, attempt => BackoffPolicy.Reconnect(attempt, moment.Random, retry.Floor, step.State.Settings));

    private static Step RetryWithNewToken(Step step, Verdict.RetryWithNewToken retry, Moment moment)
    {
        var state = step.State;
        var owing = step.With(state with
        {
            Credential = state.Credential.Owed(),
            Series = state.Series with { UpgradeRetried = state.Series.UpgradeRetried || retry.AfterUpgradeRefusal },
        });
        return Reconnect(owing, retry.Cause, moment, attempt => BackoffPolicy.ReconnectFirstAtOnce(attempt, moment.Random, floor: null, state.Settings));
    }

    private static Step Reconnect(Step step, EyePopException cause, Moment moment, Func<int, TimeSpan> delayAfter)
    {
        var state = step.State;
        var since = state.Phase == Phase.Open ? SeriesStart(state, moment) : state.Series.ReconnectingSince ?? moment.Elapsed;
        var attempt = CurrentAttempt(state, moment);
        var delay = delayAfter(attempt);
        var s = state with
        {
            Phase = Phase.Connecting,
            Series = state.Series.Failed(attempt, since),
            Uploads = ImmutableList<UploadTask>.Empty,
            Waiting = state.Waiting.WithoutProbe(),
        };

        var gaveUp = moment.Elapsed - since >= s.Settings.GiveUpDuration;
        if (gaveUp && s.Sources.All(x => !x.Source.Options.Live))
        {
            return Terminate(step.With(s), cause, socketFailed: true);
        }
        var reconnecting = CancelTimers(step.With(s with { Diagnostics = s.Diagnostics.Reconnecting(cause) })).Emit(new Output.CloseSocket());
        if (gaveUp)
        {
            var ended = reconnecting.State.Sources
                .Where(x => !x.Source.Options.Live)
                .Aggregate(reconnecting, (acc, finite) => EndJob(acc, finite, cause));
            var g = ended.State;
            reconnecting = ended.With(g with
            {
                Sources = g.Sources.RemoveAll(x => !x.Source.Options.Live),
                Waiting = g.Waiting.Keeping(w => g.Sources.Any(x => x.Id == w.Id && x.Source.Options.Live)),
            });
        }

        var notified = reconnecting.State.Sources
            .Aggregate(reconnecting, (acc, source) => acc.Emit(new Output.Deliver(source.Id, new Reconnecting(cause, attempt + 1, delay))));
        // A wait is a timer of its own, so closing, a command or a stale input meets a phase, not a half-sent connect.
        return delay > TimeSpan.Zero
            ? Arm(notified.With(notified.State with { Phase = Phase.BackingOff }), delay, new TimerKind.Backoff())
            : EmitConnect(notified, moment);
    }

    private static Step Open(Step step, Moment moment)
    {
        var state = step.State;
        var s = state with
        {
            Phase = Phase.Open,
            Listening = Listening.None,
            Series = state.Series.Opened(moment.Elapsed),
            Uploads = ImmutableList<UploadTask>.Empty,
            Pending = state.Pending.RemoveAll(p => p.SentByReconnect),
            Waiting = state.Waiting.Reopened(),
        };
        if (s.Pop is { } pop)
        {
            var (id, withId) = NewId(s);
            var command = new SetPop(id, pop);
            s = withId with { Pending = withId.Pending.Insert(0, new PendingCommand(id, command, true)) };
        }
        var opening = s.Pending.Aggregate(
            step.Emit(new Output.Accept(state.Epoch)).With(s),
            (acc, pending) => acc.Emit(new Output.Send(FrameCodec.Encode(pending.Command))));
        foreach (var source in s.Sources)
        {
            // A stopping source ends here even when it waits (the head, cancelled while it was being sent). Any other waiting
            // source is not sent: the head goes after the sources sent again are answered.
            if (source.Stopping)
            {
                opening = EndStopped(opening, source);
            }
            else if (!opening.State.Waiting.Contains(source.Id))
            {
                opening = Start(opening, source, again: true);
            }
        }
        // The wait bound counts the time spent reconnecting, like the give-up limit.
        opening = TrySendHead(ExpireWaiting(opening, moment), moment);
        if (opening.State.Series.AfterFailure)
        {
            opening = opening.State.Sources.Aggregate(opening, (acc, source) => acc.Emit(new Output.Deliver(source.Id, new Reconnected())));
        }
        return opening.With(opening.State with { Series = opening.State.Series.Recovered() });
    }
}
