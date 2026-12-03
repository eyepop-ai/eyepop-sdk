using EyePop.Protocol;

namespace EyePop.Core;

/// <summary>Uploads: when a source starts, which bytes go out as the server grants credit, and what a failed read of the caller's stream does.</summary>
internal static partial class Machine
{
    // A known length up to this goes as one combined frame, anything else in chunks.
    private const long CombinedLimit = 8 * 1024 * 1024;
    private const long ChunkSize = 64 * 1024;

    private static State Start(State state, OpenSource open, List<Output> outputs, bool again = false)
    {
        var header = ToCommand(open.Id, open.Source);
        // The server drops what it queued, and the waiting sources are all the SDK has of its own.
        var s = open.Source.Options.Preempt ? Preempt(state, open.Id, outputs) : state;
        s = s with { Sources = s.Sources.Replace(open, open with { AwaitingResend = false, SentAgain = again }) };
        switch (open.Source.Media)
        {
            case Media.Upload upload when upload.Content.Length is <= CombinedLimit and { } length:
                if (upload.Content is UploadContent.BytesContent bytes)
                {
                    outputs.Add(new Output.Send(FrameCodec.Combined(header, bytes.Bytes)));
                    return s;
                }
                var token = s.NextId; // the one AddUpload gives the task
                outputs.Add(new Output.ReadUpload(s.Epoch, open.Id, token, null, upload.Content, length, true));
                return AddUpload(s, open.Id, null, upload.Content, requested: true, header: header);
            case Media.Upload upload:
                outputs.Add(new Output.Send(FrameCodec.Encode(header)));
                return AddUpload(s, open.Id, null, upload.Content);
            case Media.Group group:
                outputs.Add(new Output.Send(FrameCodec.Encode(header)));
                for (var index = 0; index < group.Members.Count; index++)
                {
                    if (group.Members[index] is Media.Upload member)
                    {
                        s = AddUpload(s, open.Id, index, member.Content);
                    }
                }
                return s;
            default:
                outputs.Add(new Output.Send(FrameCodec.Encode(header)));
                return s;
        }
    }

    // Each task gets its own token (the state's next id), so an answer to a read of an earlier send of this source finds no task.
    private static State AddUpload(State state, string id, int? member, UploadContent content, bool requested = false, SetSource? header = null)
    {
        var task = new UploadTask(id, state.NextId, member, content, Requested: requested, Header: header);
        return state with { NextId = state.NextId + 1, Uploads = state.Uploads.Add(task) };
    }

    private static State AddCredit(State state, string id, long? member, long bytes, List<Output> outputs)
    {
        var task = state.Uploads.FirstOrDefault(t => t.Id == id && t.Member == member && t.Header is null);
        return task is null
            ? state
            : Pump(state with { Uploads = state.Uploads.Replace(task, task with { Credit = task.Credit + bytes }) }, outputs);
    }

    // Only the first chunked upload may send, because a chunk frame names no upload.
    private static State Pump(State state, List<Output> outputs)
    {
        var current = state.Uploads.FirstOrDefault(t => t.Header is null);
        if (current is null || current.Requested || current.Credit <= 0)
        {
            return state;
        }
        var left = current.Content.Length is { } length ? length - current.Sent : long.MaxValue;
        outputs.Add(new Output.ReadUpload(state.Epoch, current.Id, current.Token, current.Member, current.Content, Math.Min(Math.Min(current.Credit, ChunkSize), left), false));
        return state with { Uploads = state.Uploads.Replace(current, current with { Requested = true }) };
    }

    private static State ReadUploaded(State state, Input.UploadRead read, List<Output> outputs)
    {
        var task = state.Uploads.FirstOrDefault(t => t.Id == read.Id && t.Token == read.Token);
        if (task is null)
        {
            return state;
        }
        if (task.Header is { } header)
        {
            outputs.Add(new Output.Send(FrameCodec.Combined(header, read.Data)));
            return state with { Uploads = state.Uploads.Remove(task) };
        }
        if (read.Data.Length > 0)
        {
            outputs.Add(new Output.Send(FrameCodec.Chunk(read.Data)));
        }
        var spent = task with { Credit = task.Credit - read.Data.Length, Requested = false, Sent = task.Sent + read.Data.Length };
        // With a known length the upload is over when its bytes are sent: waiting for an empty read would stall on spent credit.
        if (read.Last || spent.Content.Length <= spent.Sent)
        {
            outputs.Add(new Output.Send(FrameCodec.Encode(new Uploaded(read.Id, read.Member))));
            return Pump(state with { Uploads = state.Uploads.Remove(task) }, outputs);
        }
        return Pump(state with { Uploads = state.Uploads.Replace(task, spent) }, outputs);
    }

    // The caller's own stream failed to open or read. StopOnWire stops the source on the wire if the server holds a
    // half-sent upload, and ends its Job at once if nothing of it was sent (a whole read). Either way
    // the Job ends with that failure unless the caller cancelled it. A failure of a read that no upload waits for
    // (another socket's, a send of the source that was replaced, a cancelled source) is stale.
    private static State UploadBroke(State state, Input.UploadFailed failed, Moment moment, List<Output> outputs)
    {
        if (!state.Uploads.Any(t => t.Id == failed.Id && t.Token == failed.Token)
            || state.Sources.FirstOrDefault(x => x.Id == failed.Id) is not { } source)
        {
            return state;
        }
        var broken = source with { StreamFailure = failed.Cause };
        state = state with { Sources = state.Sources.Replace(source, broken) };
        return StopOnWire(state, broken, moment, outputs);
    }

    // The next upload may be waiting on this one, so every removal looks again.
    private static State RemoveUploads(State state, string id, List<Output> outputs) =>
        Pump(state with { Uploads = state.Uploads.RemoveAll(t => t.Id == id) }, outputs);
}
