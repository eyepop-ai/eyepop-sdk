namespace EyePop;

/// <summary>A photo to run, with its options, set with <c>with</c>, such as <c>photo with { Roi = roi }</c>.</summary>
public sealed record Photo : Source
{
    internal byte[]? Bytes { get; private init; }

    internal string? Path { get; private init; }

    internal string? Address { get; private init; }

    internal string? AssetUuid { get; private init; }

    internal IReadOnlyList<Photo>? Members { get; private init; }

    internal bool IsOnePlainRequest => (Bytes is not null || Path is not null) && !IsRecorded;

    private bool IsRecorded => MediaCacheSeconds is not (null or 0) || Dataset is not null;

    private Photo()
    {
    }

    /// <summary>A photo in memory, such as the bytes of a JPEG.</summary>
    public static Photo FromBytes(byte[] bytes) => new() { Bytes = bytes };

    /// <summary>A photo in a file, read when it runs.</summary>
    public static Photo FromFile(string path) => new() { Path = path };

    /// <summary>A photo at an address that EyePop reads, such as <c>https://example.com/dog.jpg</c>. Without a scheme it is the path of a file.</summary>
    public static Photo FromUrl(string address) =>
        SourceAddress.IsPath(address) ? FromFile(address) : new() { Address = address };

    /// <summary>An image asset of a dataset.</summary>
    public static Photo FromAsset(string assetUuid) => new() { AssetUuid = assetUuid };

    /// <summary>Several images run as one inference, with one <see cref="Result"/>. Options are set on the group, not on its members.</summary>
    /// <param name="members">Photos from bytes, files or addresses, in the order the ability sees them.</param>
    /// <exception cref="ArgumentException">A member is an asset or a group.</exception>
    public static Photo FromGroup(params IEnumerable<Photo> members)
    {
        Photo[] listedMembers = [.. members];
        if (listedMembers.Any(member => member.AssetUuid is not null || member.Members is not null))
            throw new ArgumentException("A group takes photos from bytes, files and addresses.", nameof(members));
        return new() { Members = listedMembers };
    }
}
