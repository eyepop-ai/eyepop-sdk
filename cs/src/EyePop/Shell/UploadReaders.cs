using EyePop.Core;

namespace EyePop.Shell;

/// <summary>
/// The open upload readers of a Pipeline, by upload token, and the work of reading them for the core. Thread-safe:
/// the table has its own guard. The caller's stream runs code in Dispose, so a reader is only ever disposed in a background task.
/// </summary>
internal sealed class UploadReaders(BackgroundTasks tasks, Post post, Func<State> current)
{
    private readonly Dictionary<int, UploadReader> _readers = new();

    public void StartRead(Output.ReadUpload read) => tasks.Spawn(() => Read(read), read.Epoch);

    /// <summary>Closes the readers of one Job.</summary>
    public void Close(string jobId) => DisposeInBackground(TakeAll(jobId));

    /// <summary>Closes every reader.</summary>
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

    // Null: the read is for a socket that is gone, or no upload task waits for it any more (its Job ended), and
    // nothing is opened for it. The Job can still end after this returns and before the read runs: the reader is
    // disposed then, and its read fails without calling the caller's stream factory (see UploadReader).
    // The state is checked inside the guard, and the Pipeline publishes a state before it closes the readers of a Job that
    // ended in it, so a reader is never opened for a Job whose readers were already closed.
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

    // The jobId null takes the readers of every Job.
    private List<UploadReader> TakeAll(string? jobId)
    {
        lock (_readers)
        {
            var taken = _readers.Where(r => jobId is null || r.Value.JobId == jobId).ToList();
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
