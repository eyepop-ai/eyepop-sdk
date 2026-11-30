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
    public async Task A_stream_opened_while_the_reader_is_disposed_is_disposed_too()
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
}
