using EyePop.Shell;
using Xunit;

namespace EyePop.Tests;

public class UploadReaderTests
{
    private class TrackedStream : MemoryStream
    {
        public bool Closed { get; private set; }

        protected override void Dispose(bool disposing)
        {
            Closed = true;
            base.Dispose(disposing);
        }
    }

    [Fact]
    public async Task A_disposed_reader_never_calls_the_stream_factory_and_its_read_fails()
    {
        var opened = 0;
        var reader = new UploadReader("job", UploadContent.FromStream(() =>
        {
            opened++;
            return new MemoryStream();
        }));

        reader.Dispose();

        await Assert.ThrowsAsync<ObjectDisposedException>(() => reader.ReadAsync(10, false, CancellationToken.None));
        Assert.Equal(0, opened);
    }

    [Fact]
    public async Task A_stream_opened_after_Dispose_ran_is_disposed_too()
    {
        UploadReader? reader = null;
        var stream = new TrackedStream();
        reader = new UploadReader("job", UploadContent.FromStream(() =>
        {
            reader!.Dispose();
            return stream;
        }));

        await Assert.ThrowsAsync<ObjectDisposedException>(() => reader.ReadAsync(10, false, CancellationToken.None));
        Assert.True(stream.Closed);
    }

    [Fact]
    public async Task A_disposed_reader_of_bytes_fails_too()
    {
        var reader = new UploadReader("job", UploadContent.FromBytes(new byte[] { 1, 2, 3 }));

        reader.Dispose();

        await Assert.ThrowsAsync<ObjectDisposedException>(() => reader.ReadAsync(10, false, CancellationToken.None));
    }

    [Fact]
    public async Task Disposing_twice_closes_the_stream_once()
    {
        var closes = 0;
        var reader = new UploadReader("job", UploadContent.FromStream(() => new CountingStream(() => closes++)));
        await reader.ReadAsync(10, false, CancellationToken.None);

        reader.Dispose();
        reader.Dispose();

        Assert.Equal(1, closes);
    }

    private sealed class CountingStream(Action closed) : MemoryStream(new byte[] { 1, 2, 3 })
    {
        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                closed();
            }
            base.Dispose(disposing);
        }
    }

    [Fact]
    public async Task A_stream_that_throws_while_closing_does_not_fail_Dispose()
    {
        var reader = new UploadReader("job", UploadContent.FromStream(() => new CountingStream(() => throw new IOException("broken"))));
        await reader.ReadAsync(10, false, CancellationToken.None);

        reader.Dispose();
    }
}
