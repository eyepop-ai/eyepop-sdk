namespace EyePop;

internal sealed record Upload(long Credit, bool Over)
{
    public static readonly Upload New = new(0, false);

    public static UploadStep OnUpload(Upload upload, IUploadEvent uploadEvent)
    {
        if (upload.Over)
            return new UploadStep(upload);

        return uploadEvent switch
        {
            Send send => NextStep(upload with { Credit = send.Credit ?? 0 }),
            Credit credit => NextStep(upload with { Credit = upload.Credit + (credit.Bytes ?? 0) }),
            ChunkSent chunkSent => NextStep(upload with { Credit = upload.Credit - chunkSent.Bytes }),
            StreamEnded => new UploadStep(upload with { Over = true }, new UploadedAction()),
            _ => new UploadStep(upload with { Over = true }),
        };
    }

    private static UploadStep NextStep(Upload upload) =>
        upload.Credit > 0 ? new UploadStep(upload, new ChunkAction(upload.Credit)) : new UploadStep(upload);
}

internal sealed record UploadStep(Upload Upload, UploadAction? Action = null);

internal abstract record UploadAction;

internal sealed record ChunkAction(long BytesAtMost) : UploadAction;

internal sealed record UploadedAction : UploadAction;

internal interface IUploadEvent
{
    public static IUploadEvent? In(Message message) => (IUploadEvent?)message.Send ?? (IUploadEvent?)message.Credit ?? message.End;
}

internal sealed record ChunkSent(long Bytes) : IUploadEvent;

internal sealed record StreamEnded : IUploadEvent;

internal sealed record Stopped : IUploadEvent;
