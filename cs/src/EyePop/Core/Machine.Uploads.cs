using EyePop.Protocol;

namespace EyePop.Core;

/// <summary>Uploads: when a source starts, which bytes go out as the server grants credit, and what a failed read of the caller's stream does.</summary>
internal static partial class Machine
{
    // A known length up to this goes as one combined frame, anything else in chunks.
    private const long CombinedLimit = 8 * 1024 * 1024;
    private const long ChunkSize = 64 * 1024;

    private static Step Start(Step step, OpenSource open, bool again = false)
    {
        var header = ToCommand(open.Id, open.Source);
        var state = step.State;
        var started = step.With(state with { Sources = state.Sources.Replace(open, open with { Send = again ? SendState.SentAgain : SendState.Sent }) });
        var s = started.State;
        switch (open.Source.Media)
        {
            case Media.Upload upload when upload.Content.Length is <= CombinedLimit and { } length:
                if (upload.Content is UploadContent.BytesContent bytes)
                {
                    return started.Emit(new Output.Send(FrameCodec.Combined(header, bytes.Bytes)));
                }
                var token = s.NextId; // the one AddUpload gives the task
                var reading = started.Emit(new Output.ReadUpload(s.Epoch, open.Id, token, null, upload.Content, length, true));
                return reading.With(AddUpload(s, open.Id, null, upload.Content, requested: true, header: header));
            case Media.Upload upload:
                return started.Emit(new Output.Send(FrameCodec.Encode(header))).With(AddUpload(s, open.Id, null, upload.Content));
            case Media.Group group:
                var uploads = s;
                for (var index = 0; index < group.Members.Count; index++)
                {
                    if (group.Members[index] is Media.Upload member)
                    {
                        uploads = AddUpload(uploads, open.Id, index, member.Content);
                    }
                }
                return started.Emit(new Output.Send(FrameCodec.Encode(header))).With(uploads);
            default:
                return started.Emit(new Output.Send(FrameCodec.Encode(header)));
        }
    }

    // Each task gets its own token (the state's next id), so an answer to a read of an earlier send of this source finds no task.
    private static State AddUpload(State state, string id, int? member, UploadContent content, bool requested = false, SetSource? header = null)
    {
        var task = new UploadTask(id, state.NextId, member, content, Requested: requested, Header: header);
        return state with { NextId = state.NextId + 1, Uploads = state.Uploads.Add(task) };
    }

    private static Step AddCredit(Step step, string id, long? member, long bytes)
    {
        var state = step.State;
        var task = state.Uploads.FirstOrDefault(t => t.Id == id && t.Member == member && t.Header is null);
        return task is null
            ? step
            : Pump(step.With(state with { Uploads = state.Uploads.Replace(task, task with { Credit = task.Credit + bytes }) }));
    }

    // Only the first chunked upload may send, because a chunk frame names no upload.
    private static Step Pump(Step step)
    {
        var state = step.State;
        var current = state.Uploads.FirstOrDefault(t => t.Header is null);
        if (current is null || current.Requested || current.Credit <= 0)
        {
            return step;
        }
        var left = current.Content.Length is { } length ? length - current.Sent : long.MaxValue;
        return step
            .Emit(new Output.ReadUpload(state.Epoch, current.Id, current.Token, current.Member, current.Content, Math.Min(Math.Min(current.Credit, ChunkSize), left), false))
            .With(state with { Uploads = state.Uploads.Replace(current, current with { Requested = true }) });
    }

    private static Step ReadUploaded(Step step, Input.UploadRead read)
    {
        var state = step.State;
        var task = state.Uploads.FirstOrDefault(t => t.Id == read.Id && t.Token == read.Token);
        if (task is null)
        {
            return step;
        }
        if (task.Header is { } header)
        {
            return step.Emit(new Output.Send(FrameCodec.Combined(header, read.Data))).With(state with { Uploads = state.Uploads.Remove(task) });
        }
        var sent = read.Data.Length > 0 ? step.Emit(new Output.Send(FrameCodec.Chunk(read.Data))) : step;
        var spent = task with { Credit = task.Credit - read.Data.Length, Requested = false, Sent = task.Sent + read.Data.Length };
        // With a known length the upload is over when its bytes are sent: waiting for an empty read would stall on spent credit.
        if (read.Last || spent.Content.Length <= spent.Sent)
        {
            return Pump(sent.Emit(new Output.Send(FrameCodec.Encode(new Uploaded(read.Id, read.Member)))).With(state with { Uploads = state.Uploads.Remove(task) }));
        }
        return Pump(sent.With(state with { Uploads = state.Uploads.Replace(task, spent) }));
    }

    // The caller's own stream failed to open or read. StopOnWire stops the source on the wire if the server holds a
    // half-sent upload, and ends its Run at once if nothing of it was sent (a whole read). Either way
    // the Run ends with that failure unless the caller cancelled it. A failure of a read that no upload waits for
    // (another socket's, a send of the source that was replaced, a cancelled source) is stale.
    private static Step UploadBroke(Step step, Input.UploadFailed failed, Moment moment)
    {
        var state = step.State;
        if (!state.Uploads.Any(t => t.Id == failed.Id && t.Token == failed.Token)
            || state.Sources.FirstOrDefault(x => x.Id == failed.Id) is not { } source)
        {
            return step;
        }
        // A cancel wins over a failed stream, and the cancelled source is still stopped on the wire again.
        var broken = source.Stop is StopCause.Cancelled ? source : source with { Stop = new StopCause.StreamFailed(failed.Cause) };
        return StopOnWire(step.With(state with { Sources = state.Sources.Replace(source, broken) }), broken, moment);
    }

    // The next upload may be waiting on this one, so every removal looks again.
    private static Step RemoveUploads(Step step, string id) =>
        Pump(step.With(step.State with { Uploads = step.State.Uploads.RemoveAll(t => t.Id == id) }));
}
