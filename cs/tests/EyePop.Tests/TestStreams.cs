namespace EyePop.Tests;

/// <summary>A stream that records that it was closed.</summary>
internal class TrackedStream(int length = 0) : MemoryStream(new byte[length])
{
    public volatile bool Closed;

    protected override void Dispose(bool disposing)
    {
        Closed = true;
        base.Dispose(disposing);
    }
}

/// <summary>A stream whose Dispose waits until the test releases it.</summary>
internal sealed class BlockingDisposeStream : MemoryStream
{
    public readonly ManualResetEventSlim Entered = new();
    public readonly ManualResetEventSlim Release = new();

    public BlockingDisposeStream() : base(new byte[10_000]) { }

    protected override void Dispose(bool disposing)
    {
        Entered.Set();
        Release.Wait();
        base.Dispose(disposing);
    }
}

internal sealed class ThrowingDisposeStream : MemoryStream
{
    public ThrowingDisposeStream() : base(new byte[10_000]) { }

    protected override void Dispose(bool disposing) => throw new IOException("dispose failed");
}

/// <summary>A stream whose read never returns until it is cancelled.</summary>
internal sealed class HangingStream : Stream
{
    public volatile bool Reading;

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
    {
        Reading = true;
        await Task.Delay(Timeout.Infinite, ct);
        return 0;
    }

    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}

internal sealed class BrokenStream : TrackedStream
{
    public BrokenStream() : base(10) { }

    public override int Read(byte[] buffer, int offset, int count) => throw new IOException("read failed");
    public override int Read(Span<byte> buffer) => throw new IOException("read failed");
    public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default) => throw new IOException("read failed");
    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken ct) => throw new IOException("read failed");
}

/// <summary>A stream whose read fails only after the test opens the gate, and which counts its disposals.</summary>
internal sealed class CountedStream : MemoryStream
{
    public readonly ManualResetEventSlim Gate = new();
    public volatile bool Reading;
    public int Disposals;

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
    {
        Reading = true;
        await Task.Run(Gate.Wait);
        throw new IOException("read failed late");
    }

    protected override void Dispose(bool disposing)
    {
        Interlocked.Increment(ref Disposals);
        base.Dispose(disposing);
    }
}
