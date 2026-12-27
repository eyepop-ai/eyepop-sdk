namespace EyePop;

internal sealed record PhotoOrigin
{
    private const string UntypedImage = "image/*";

    public string? Url { get; private init; }

    public string? AssetUuid { get; private init; }

    public SetSourceUpload? Upload { get; private init; }

    public IReadOnlyList<GroupMember>? Group { get; private init; }

    public ReadOnlyMemory<byte>? Media { get; private init; }

    public static async Task<PhotoOrigin> ReadAsync(
        Photo photo, Func<string, Stream> openFile, CancellationToken cancellationToken)
    {
        if (photo.Address is { } address)
            return new PhotoOrigin { Url = address };
        if (photo.AssetUuid is { } assetUuid)
            return new PhotoOrigin { AssetUuid = assetUuid };
        if (photo.Members is { } members)
            return await ReadGroupAsync(members, openFile, cancellationToken).ConfigureAwait(false);

        var image = await ReadImageAsync(photo, openFile, cancellationToken).ConfigureAwait(false);
        var upload = new SetSourceUpload { ContentType = ContentTypeOf(photo) };
        return new PhotoOrigin { Upload = upload, Media = image };
    }

    private static async Task<PhotoOrigin> ReadGroupAsync(
        IReadOnlyList<Photo> members, Func<string, Stream> openFile, CancellationToken cancellationToken)
    {
        var groupMembers = new List<GroupMember>();
        var uploadedImages = new List<byte>();
        foreach (var member in members)
        {
            if (member.Address is { } address)
            {
                groupMembers.Add(new GroupMemberUrl { Url = address });
                continue;
            }
            var image = await ReadImageAsync(member, openFile, cancellationToken).ConfigureAwait(false);
            var upload = new GroupMemberUploadUpload { ContentType = ContentTypeOf(member), Bytes = image.Length };
            groupMembers.Add(new GroupMemberUpload { Upload = upload });
            uploadedImages.AddRange(image);
        }
        ReadOnlyMemory<byte>? media = null;
        if (uploadedImages.Count > 0)
            media = uploadedImages.ToArray();
        return new PhotoOrigin { Group = groupMembers, Media = media };
    }

    private static async Task<byte[]> ReadImageAsync(
        Photo photo, Func<string, Stream> openFile, CancellationToken cancellationToken) =>
        photo.Bytes ?? await LocalFile.ReadAsync(photo.Path!, openFile, cancellationToken).ConfigureAwait(false);

    private static string ContentTypeOf(Photo photo)
    {
        if (photo.Path is null)
            return UntypedImage;
        var fileType = LocalFile.ContentTypeOf(photo.Path);
        return fileType.StartsWith("image/", StringComparison.Ordinal) ? fileType : UntypedImage;
    }
}
