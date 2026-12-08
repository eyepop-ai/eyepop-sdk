using EyePop.Core;

namespace EyePop.Shell;

/// <summary>The open upload readers by upload token. A reader is disposed only in a background task, since the caller's stream runs code in Dispose. Thread-safe.</summary>
internal sealed class UploadReaders(BackgroundTasks tasks, Post post, Func<State> current)
{
    private readonly Dictionary<int, UploadReader> _readers = new();

    public void StartRead(Output.ReadUpload read) => tasks.Spawn(() => Read(read), read.Epoch);

    public void Close(string runId) => DisposeInBackground(TakeAll(runId));

    public void CloseAll() => DisposeInBackground(TakeAll(null));

    private async Task Read(Output.ReadUpload read)
    {
        if (ReaderFor(read) is not { } reader)
        {
            return;
        }
        try
        {
            var (data, last) = await reader.ReadAsync(read.Count, read.Whole, tasks.Lifetime).ConfigureAwait(false);
            if (last || read.Whole)
            {
                DisposeInBackground(Take(read.Token, reader));
            }
            // The core drops the answer to a read for a socket that has been replaced.
            post(new Input.UploadRead(read.Epoch, read.Id, read.Token, read.Member, data, last || read.Whole));
        }
        catch (Exception) when (tasks.Cancelled)
        {
            // The Pipeline closed: the read is moot, whatever ended it (its cancellation, or its reader disposed).
        }
        catch (Exception e)
        {
            // The caller's stream threw: whatever it threw, including its own cancellation and timeouts. The core drops
            // the report when the read is stale; the stream closes either way.
            DisposeInBackground(Take(read.Token, reader));
            post(new Input.UploadFailed(read.Epoch, read.Id, read.Token, e));
        }
    }

    // Null: the read is stale (socket gone or Run ended), so nothing is opened. The state is checked inside the guard, and the Pipeline publishes a state
    // before it closes a Run's readers, so none is opened for a closed Run.
    private UploadReader? ReaderFor(Output.ReadUpload read)
    {
        lock (_readers)
        {
            var state = current();
            if (read.Epoch != state.Epoch || state.Phase != Phase.Open
                || !state.Uploads.Any(t => t.Id == read.Id && t.Token == read.Token))
            {
                return null;
            }
            if (!_readers.TryGetValue(read.Token, out var reader))
            {
                reader = UploadReader.For(read.Id, read.Content);
                _readers[read.Token] = reader;
            }
            return reader;
        }
    }

    // Only the reader that was stored under the token may be taken: one that was taken already is disposed by whoever took it.
    private List<UploadReader> Take(int token, UploadReader reader)
    {
        lock (_readers)
        {
            if (_readers.TryGetValue(token, out var stored) && ReferenceEquals(stored, reader))
            {
                _readers.Remove(token);
                return [reader];
            }
            return [];
        }
    }

    private List<UploadReader> TakeAll(string? runId)
    {
        lock (_readers)
        {
            var taken = _readers.Where(r => runId is null || r.Value.RunId == runId).ToList();
            foreach (var (token, _) in taken)
            {
                _readers.Remove(token);
            }
            return taken.Select(r => r.Value).ToList();
        }
    }

    private void DisposeInBackground(List<UploadReader> readers)
    {
        if (readers.Count > 0)
        {
            tasks.Spawn(() =>
            {
                readers.ForEach(reader => reader.Dispose());
                return Task.CompletedTask;
            }, epoch: null);
        }
    }
}
