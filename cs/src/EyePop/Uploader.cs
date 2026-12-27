using System.Threading.Channels;

namespace EyePop;

internal sealed class Uploader(UploadedMedia media, string sourceId) : IAsyncDisposable
{
    private const int FileSliceBytes = 64 * 1024;

    private readonly Stream mediaBytes = media.Open();
    private readonly Channel<IUploadEvent> events = Channel.CreateUnbounded<IUploadEvent>();
    private readonly CancellationTokenSource stopping = new();
    private Upload upload = Upload.New;
    private Task uploading = Task.CompletedTask;

    public void Advance(IUploadEvent uploadEvent) => events.Writer.TryWrite(uploadEvent);

    public Task UploadAsync(PipelineSocket socket)
    {
        uploading = UploadUntilOverAsync(socket);
        return uploading;
    }

    public async ValueTask DisposeAsync()
    {
        Advance(new Stopped());
        await stopping.CancelAsync().ConfigureAwait(false);
        await uploading.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        stopping.Dispose();
        media.Close(mediaBytes);
    }

    private async Task UploadUntilOverAsync(PipelineSocket socket)
    {
        var buffer = new byte[FileSliceBytes];
        await foreach (var uploadEvent in events.Reader.ReadAllAsync().ConfigureAwait(false))
        {
            var action = ActionOn(uploadEvent);
            while (action is ChunkAction chunk)
            {
                var roomLength = (int)Math.Min(chunk.BytesAtMost, buffer.Length);
                var room = buffer.AsMemory(0, roomLength);
                var byteCount = await media.ReadAsync(mediaBytes, room, stopping.Token).ConfigureAwait(false);
                if (byteCount == 0)
                {
                    var streamEnded = new StreamEnded();
                    action = ActionOn(streamEnded);
                }
                else
                {
                    var fileSlice = buffer.AsMemory(0, byteCount);
                    await socket.SendChunkAsync(fileSlice, stopping.Token).ConfigureAwait(false);
                    var chunkSent = new ChunkSent(byteCount);
                    action = ActionOn(chunkSent);
                }
            }
            if (action is UploadedAction)
            {
                var uploaded = new Uploaded { Type = UploadedType.Uploaded, Id = sourceId };
                await socket.SendAsync(uploaded, media: null, stopping.Token).ConfigureAwait(false);
            }
            if (upload.Over)
                return;
        }
    }

    private UploadAction? ActionOn(IUploadEvent uploadEvent)
    {
        var step = Upload.OnUpload(upload, uploadEvent);
        upload = step.Upload;
        return step.Action;
    }
}
