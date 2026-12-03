using EyePop.Core;

namespace EyePop.Shell;

/// <summary>The open upload readers of a Pipeline, by upload token. Not thread-safe: the Pipeline calls it under its lock.</summary>
internal sealed class UploadReaders
{
    private readonly Dictionary<int, UploadReader> _readers = new();

    /// <summary>The reader of this upload, opened on its first read.</summary>
    public UploadReader For(Output.ReadUpload read)
    {
        if (!_readers.TryGetValue(read.Token, out var reader))
        {
            reader = UploadReader.For(read.Id, read.Content);
            _readers[read.Token] = reader;
        }
        return reader;
    }

    // Only the reader that was stored under the token may be taken: one that was taken already is disposed by whoever took it.
    // The caller disposes what is returned, outside its lock: the caller's stream runs code in Dispose.
    public List<UploadReader> Take(int token, UploadReader reader)
    {
        if (_readers.TryGetValue(token, out var stored) && ReferenceEquals(stored, reader))
        {
            _readers.Remove(token);
            return [reader];
        }
        return [];
    }

    /// <summary>Takes the readers of one Job, or of every Job.</summary>
    public List<UploadReader> TakeAll(string? jobId = null)
    {
        var taken = _readers.Where(r => jobId is null || r.Value.JobId == jobId).ToList();
        foreach (var (token, _) in taken)
        {
            _readers.Remove(token);
        }
        return taken.Select(r => r.Value).ToList();
    }
}
