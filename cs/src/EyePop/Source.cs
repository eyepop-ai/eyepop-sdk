using EyePop.Protocol;

namespace EyePop;

/// <summary>What the pipeline processes: a <see cref="Url"/>, an <see cref="Asset"/>, an <see cref="Upload"/> or a <see cref="Group"/>.</summary>
public abstract record Media
{
    private protected Media() { }

    private protected static string NonBlank(string value, string refusal) =>
        string.IsNullOrWhiteSpace(value) ? throw new EyePopException(ErrorKind.InvalidConfig, refusal) : value;
}

/// <summary>A group member: a <see cref="Url"/> or an <see cref="Upload"/>.</summary>
public abstract record Member : Media
{
    private protected Member() { }
}

/// <summary>A URL the EyePop server can reach.</summary>
/// <param name="Address">The URL to fetch.</param>
/// <exception cref="EyePopException">Kind <see cref="ErrorKind.InvalidConfig"/>: <paramref name="Address"/> is null, empty or blank.</exception>
public sealed record Url(string Address) : Member
{
    /// <summary>The URL.</summary>
    public string Address
    {
        get;
        init => field = Checked(value);
    } = Checked(Address);

    private static string Checked(string address) => NonBlank(address, "a URL source needs an address");
}

/// <summary>An asset the EyePop platform already holds, named by its UUID.</summary>
/// <param name="Uuid">The asset's UUID.</param>
/// <exception cref="EyePopException">Kind <see cref="ErrorKind.InvalidConfig"/>: <paramref name="Uuid"/> is null, empty or blank.</exception>
public sealed record Asset(string Uuid) : Media
{
    /// <summary>The asset's UUID.</summary>
    public string Uuid
    {
        get;
        init => field = Checked(value);
    } = Checked(Uuid);

    private static string Checked(string uuid) => NonBlank(uuid, "an asset source needs an asset UUID");
}

/// <summary>Several members the ability sees together, in order.</summary>
/// <param name="Members">The members, in the order the ability sees them.</param>
/// <exception cref="EyePopException">Kind <see cref="ErrorKind.InvalidConfig"/>: <paramref name="Members"/> is null or empty, or holds a null.</exception>
public sealed record Group(params Member[] Members) : Media
{
    /// <summary>The members, in the order the ability sees them. The group keeps its own copy of the array it is given.</summary>
    public Member[] Members
    {
        get;
        init => field = Checked(value);
    } = Checked(Members);

    private static Member[] Checked(Member[] members) =>
        members is null || members.Length == 0 || members.Any(m => m is null)
            ? throw new EyePopException(ErrorKind.InvalidConfig, "a group needs members, none of them null")
            : [.. members];
}

/// <summary>
/// Bytes the SDK sends to the pipeline. A known length of 8 MiB or less is sent in one message, unless the upload is a member of a
/// <see cref="Group"/>; anything else is sent in chunks.
/// </summary>
public sealed record Upload : Member
{
    /// <summary>An upload of content held in memory.</summary>
    /// <param name="contentType">The media type of the content.</param>
    /// <param name="bytes">The bytes to send. The SDK does not copy them, so do not change them until the Run ends.</param>
    /// <exception cref="EyePopException">Kind <see cref="ErrorKind.InvalidConfig"/>: <paramref name="contentType"/> is null, empty or blank.</exception>
    public Upload(string contentType, ReadOnlyMemory<byte> bytes)
    {
        ContentType = contentType;
        Content = new UploadContent.BytesContent(bytes);
    }

    /// <summary>An upload read from a stream the SDK opens when it sends, and again each time the source is sent again.</summary>
    /// <param name="contentType">The media type of the content.</param>
    /// <param name="open">Opens a new stream at the start of the content. The SDK closes each stream it opens.</param>
    /// <param name="length">The number of bytes in the stream, if known.</param>
    /// <exception cref="EyePopException">Kind <see cref="ErrorKind.InvalidConfig"/>: <paramref name="contentType"/> is null, empty or blank, <paramref name="open"/> is null, or <paramref name="length"/> is negative.</exception>
    public Upload(string contentType, Func<Stream> open, long? length = null)
    {
        ContentType = contentType;
        if (open is null)
        {
            throw new EyePopException(ErrorKind.InvalidConfig, "an upload needs content");
        }
        Content = length is < 0
            ? throw new EyePopException(ErrorKind.InvalidConfig, "an upload length cannot be negative")
            : new UploadContent.StreamContent(open, length);
    }

    /// <summary>The media type of the content, such as <c>image/jpeg</c> or <c>video/mp4</c>.</summary>
    public string ContentType
    {
        get;
        init => field = NonBlank(value, "an upload needs a content type");
    }

    internal UploadContent Content { get; }
}

internal abstract record UploadContent
{
    public abstract long? Length { get; }

    private UploadContent() { }

    public sealed record BytesContent(ReadOnlyMemory<byte> Bytes) : UploadContent
    {
        public override long? Length => Bytes.Length;
    }

    public sealed record StreamContent(Func<Stream> Open, long? KnownLength) : UploadContent
    {
        public override long? Length => KnownLength;
    }
}

/// <summary>Parameter values by name, such as <c>new Params { ["confidence"] = 0.5 }</c>. It takes the values <see cref="Ability.Params"/> takes.</summary>
public sealed class Params : Dictionary<string, object?>;

/// <summary>What to process, and the options to process it with. Pass it to <see cref="Pipeline.Run(Source)"/>.</summary>
/// <param name="Media">What to process.</param>
/// <param name="Params">Parameter values for this source only, by the <see cref="Ability.Id"/> of the ability they are for.</param>
/// <param name="Roi">A region that crops every frame before inference. Coordinates are source pixels.</param>
/// <param name="Camera">Calibration of the camera that made the source.</param>
/// <param name="Fps">How often a video or live stream is processed, as a fraction string: <c>1/1</c> is one frame per second. Null takes it from <see cref="Pop.Defaults"/>, and without one there every frame is processed.</param>
/// <param name="Live">True for a live source that its URL does not show to be one, such as a live stream over https or a live upload. An <c>rtsp</c>, <c>rtsps</c>, <c>rtmp</c> or <c>rtmps</c> URL is always live. Do not set it on a <see cref="Group"/>: the server refuses it with <c>invalid_request</c>. A Pipeline holds one live source at a time: a second one is refused with <c>live_source_open</c>.</param>
/// <exception cref="EyePopException">Kind <see cref="ErrorKind.InvalidConfig"/>: <paramref name="Media"/> is null.</exception>
public sealed record Source(
    Media Media,
    IReadOnlyDictionary<long, Params>? Params = null,
    Roi? Roi = null,
    Camera? Camera = null,
    string? Fps = null,
    bool Live = false)
{
    /// <summary>What to process.</summary>
    public Media Media
    {
        get;
        init => field = Checked(value);
    } = Checked(Media);

    internal bool Preempt { get; init; }

    private static Media Checked(Media media) => media ?? throw new EyePopException(ErrorKind.InvalidConfig, "a source needs media");
}
