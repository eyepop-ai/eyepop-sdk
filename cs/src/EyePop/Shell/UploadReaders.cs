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

    // Only the reader that was stored under the token may remove and dispose it: one that was forgotten already was disposed then.
    public void Forget(int token, UploadReader reader)
    {
        if (_readers.TryGetValue(token, out var stored) && ReferenceEquals(stored, reader))
        {
            _readers.Remove(token);
            reader.Dispose();
        }
    }

    /// <summary>Disposes the readers of one Job, or of every Job.</summary>
    public void Dispose(string? jobId = null)
    {
        foreach (var (token, reader) in _readers.Where(r => jobId is null || r.Value.JobId == jobId).ToList())
        {
            Forget(token, reader);
        }
    }
}
