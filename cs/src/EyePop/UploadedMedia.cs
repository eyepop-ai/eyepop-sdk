namespace EyePop;

internal sealed class UploadedMedia
{
    private readonly Stream? appStream;
    private readonly string? path;
    private readonly Func<string, Stream> openFile;
    private long? startPosition;
    private bool wasRead;

    private UploadedMedia(Stream? appStream, string? path, Func<string, Stream> openFile)
    {
        this.appStream = appStream;
        this.path = path;
        this.openFile = openFile;
        ContentType = path is null ? LocalFile.UntypedVideo : LocalFile.ContentTypeOf(path);
    }

    public string ContentType { get; }

    public bool CanBeSentAgain => appStream is not { CanSeek: false } || !wasRead;

    public static UploadedMedia? Of(Media media, Func<string, Stream> openFile)
    {
        if (media.Stream is { } appStream)
            return new UploadedMedia(appStream, path: null, openFile);

        var writtenPath = media.Path ?? (SourceAddress.IsPath(media.Address) ? media.Address : null);
        if (writtenPath is null)
            return null;

        var path = LocalFile.PathOf(writtenPath);
        return new UploadedMedia(appStream: null, path, openFile);
    }

    public Stream Open()
    {
        if (appStream is null)
        {
            try
            {
                return openFile(path!);
            }
            catch (Exception failure) when (LocalFile.IsUnreadable(failure))
            {
                throw new EyePopException(ErrorCode.FileUnreadable, innerException: failure);
            }
        }
        if (appStream.CanSeek)
        {
            startPosition ??= appStream.Position;
            appStream.Position = startPosition.Value;
        }
        return appStream;
    }

    public async ValueTask<int> ReadAsync(Stream mediaBytes, Memory<byte> room, CancellationToken cancellationToken)
    {
        wasRead = true;
        try
        {
            var reading = mediaBytes.ReadAsync(room, cancellationToken).AsTask();
            return await reading.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception failure) when (path is not null && LocalFile.IsUnreadable(failure))
        {
            throw new EyePopException(ErrorCode.FileUnreadable, innerException: failure);
        }
    }

    public void Close(Stream mediaBytes)
    {
        if (appStream is null)
            mediaBytes.Dispose();
    }
}
