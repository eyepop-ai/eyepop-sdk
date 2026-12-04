namespace EyePop.Shell;

/// <summary>
/// Reads one upload's content for the shell, remembering where it stopped. The core asks for one chunk at a
/// time as credit arrives, and a stream is read once, so the position has to live here. One reader serves
/// one send of an upload: a source sent again after a reconnect gets a new reader and a new stream.
/// The core asks for one read at a time, so a reader needs no protection against concurrent reads, only against Dispose.
/// </summary>
internal abstract class UploadReader : IDisposable
{
    private UploadReader(string jobId) => JobId = jobId;

    public string JobId { get; }

    public static UploadReader For(string jobId, UploadContent content) => content switch
    {
        UploadContent.BytesContent bytes => new BytesReader(jobId, bytes.Bytes),
        UploadContent.StreamContent stream => new UploadStreamReader(jobId, stream.Open),
        _ => throw new InvalidOperationException("UploadContent is a closed hierarchy"),
    };

    /// <summary>Up to <paramref name="count"/> bytes, or all of them when <paramref name="whole"/>. Last is true once the content ended.</summary>
    public abstract Task<(ReadOnlyMemory<byte> Data, bool Last)> ReadAsync(long count, bool whole, CancellationToken ct);

    public abstract void Dispose();

    private sealed class BytesReader(string jobId, ReadOnlyMemory<byte> bytes) : UploadReader(jobId)
    {
        private volatile bool _disposed;
        private int _offset;

        public override Task<(ReadOnlyMemory<byte> Data, bool Last)> ReadAsync(long count, bool whole, CancellationToken ct)
        {
            if (_disposed)
                return Task.FromException<(ReadOnlyMemory<byte>, bool)>(new ObjectDisposedException(GetType().FullName));
            var take = whole ? bytes.Length - _offset : (int)Math.Min(count, bytes.Length - _offset);
            var slice = bytes.Slice(_offset, take);
            _offset += take;
            return Task.FromResult((slice, _offset >= bytes.Length));
        }

        public override void Dispose() => _disposed = true;
    }

    private sealed class UploadStreamReader(string jobId, Func<Stream> open) : UploadReader(jobId)
    {
        private readonly object _gate = new();
        private Stream? _stream;
        private bool _disposed;

        public override async Task<(ReadOnlyMemory<byte> Data, bool Last)> ReadAsync(long count, bool whole, CancellationToken ct)
        {
            var stream = Open();
            if (whole)
            {
                var buffer = new MemoryStream();
                await stream.CopyToAsync(buffer, ct).ConfigureAwait(false);
                return (buffer.ToArray(), true);
            }
            var chunk = new byte[count];
            var filled = 0;
            while (filled < chunk.Length)
            {
                var read = await stream.ReadAsync(chunk.AsMemory(filled), ct).ConfigureAwait(false);
                if (read == 0)
                {
                    return (chunk.AsMemory(0, filled), true);
                }
                filled += read;
            }
            return (chunk, false);
        }

        // Once disposed the caller's factory is never called, and a stream opened while Dispose ran is closed here, because
        // Dispose could not see it. The caller's code (its factory and its stream's Dispose) runs outside the gate, so it
        // never blocks Dispose.
        private Stream Open()
        {
            lock (_gate)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                if (_stream is not null)
                {
                    return _stream;
                }
            }
            var opened = open();
            bool disposed;
            lock (_gate)
            {
                disposed = _disposed;
                if (!disposed && _stream is null)
                {
                    return _stream = opened;
                }
            }
            Close(opened);
            ObjectDisposedException.ThrowIf(disposed, this);
            // The core asks for one read at a time; a second open would overwrite the stream and leak the first.
            throw new InvalidOperationException("An upload is read one read at a time.");
        }

        public override void Dispose()
        {
            Stream? stream;
            lock (_gate)
            {
                if (_disposed)
                {
                    return;
                }
                _disposed = true;
                stream = _stream;
            }
            Close(stream);
        }
    }

    // The upload is over either way: a caller's stream that throws while closing must not fail its Job or the Pipeline.
    private static void Close(Stream? stream)
    {
        try
        {
            stream?.Dispose();
        }
        catch (Exception)
        {
        }
    }
}
