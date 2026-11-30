namespace EyePop.Shell;

/// <summary>
/// Reads one upload's content for the shell, remembering where it stopped. The core asks for 64 KiB at a
/// time as credit arrives, and a stream is read once, so the position has to live here. One reader serves
/// one send of an upload: a source sent again after a reconnect gets a new reader and a new stream.
/// </summary>
internal sealed class UploadReader : IDisposable
{
    private readonly UploadContent _content;
    private readonly object _gate = new();
    private Stream? _stream;
    private bool _disposed;
    private int _offset;

    public UploadReader(string jobId, UploadContent content)
    {
        JobId = jobId;
        _content = content;
    }

    public string JobId { get; }

    /// <summary>Up to <paramref name="count"/> bytes, or all of them when <paramref name="whole"/>. Last is true once the content ended.</summary>
    public async Task<(ReadOnlyMemory<byte> Data, bool Last)> ReadAsync(long count, bool whole, CancellationToken ct)
    {
        if (_content is UploadContent.BytesContent bytes)
        {
            lock (_gate)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
            }
            var take = whole ? bytes.Bytes.Length - _offset : (int)Math.Min(count, bytes.Bytes.Length - _offset);
            var slice = bytes.Bytes.Slice(_offset, take);
            _offset += take;
            return (slice, _offset >= bytes.Bytes.Length);
        }

        var stream = Open();
        var buffer = new MemoryStream();
        if (whole)
        {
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

    // Once disposed the caller's factory is never called. A stream opened while Dispose ran, or beside one another read
    // opened first, is disposed here, because nothing else would see it. The factory runs outside the gate so a slow one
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
        var opened = ((UploadContent.StreamContent)_content).Open();
        lock (_gate)
        {
            if (_disposed)
            {
                opened.Dispose();
                throw new ObjectDisposedException(nameof(UploadReader));
            }
            if (_stream is not null)
            {
                opened.Dispose();
                return _stream;
            }
            return _stream = opened;
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }
            _disposed = true;
            _stream?.Dispose();
        }
    }
}
