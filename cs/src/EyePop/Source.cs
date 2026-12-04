using EyePop.Protocol;

namespace EyePop;

/// <summary>
/// What an upload sends. A stream that can be read only once is not accepted: a reconnect sends the upload
/// again, so it is bytes or a function that opens a new stream each time.
/// </summary>
public abstract record UploadContent
{
    /// <summary>The number of bytes, or null when not known. A known length of 8 MiB or less is sent in one message, unless the upload is a member of a <see cref="Media.Group"/>; anything else is sent in chunks.</summary>
    public abstract long? Length { get; }

    private UploadContent() { }

    /// <summary>Content held in memory.</summary>
    /// <param name="bytes">The bytes to send. The SDK does not copy them, so do not change them until the Run ends.</param>
    public static UploadContent FromBytes(ReadOnlyMemory<byte> bytes) => new BytesContent(bytes);

    /// <summary>Content read from a stream the SDK opens when it sends, and again if a reconnect sends the upload again.</summary>
    /// <param name="open">Opens a new stream at the start of the content. The SDK closes each stream it opens.</param>
    /// <param name="length">The number of bytes in the stream, if known.</param>
    /// <exception cref="EyePopException">Kind <see cref="ErrorKind.InvalidConfig"/>: <paramref name="length"/> is negative.</exception>
    public static UploadContent FromStream(Func<Stream> open, long? length = null) =>
        length is < 0
            ? throw new EyePopException(ErrorKind.InvalidConfig, "an upload length cannot be negative")
            : new StreamContent(open, length);

    internal sealed record BytesContent(ReadOnlyMemory<byte> Bytes) : UploadContent
    {
        public override long? Length => Bytes.Length;
    }

    internal sealed record StreamContent(Func<Stream> Open, long? KnownLength) : UploadContent
    {
        public override long? Length => KnownLength;
    }
}

/// <summary>What the pipeline processes: a <see cref="Url"/>, an <see cref="Asset"/>, an <see cref="Upload"/> or a <see cref="Group"/>. There is no mode option: the pipeline applies its default, which queues the source.</summary>
public abstract record Media
{
    private Media() { }

    /// <summary>A group member: a <see cref="Url"/> or an <see cref="Upload"/>, in the order the ability sees them.</summary>
    public abstract record Member : Media
    {
        private protected Member() { }
    }

    /// <summary>A URL the EyePop server can reach.</summary>
    public sealed record Url : Member
    {
        /// <summary>The URL, as given.</summary>
        public string Address { get; }

        /// <summary>Creates the media.</summary>
        /// <param name="address">The URL to fetch.</param>
        /// <exception cref="EyePopException">Kind <see cref="ErrorKind.InvalidConfig"/>: <paramref name="address"/> is null, empty or blank.</exception>
        public Url(string address)
        {
            Address = string.IsNullOrWhiteSpace(address)
                ? throw new EyePopException(ErrorKind.InvalidConfig, "a URL source needs an address")
                : address;
        }
    }

    /// <summary>An asset the EyePop platform already holds, named by its UUID.</summary>
    public sealed record Asset : Media
    {
        /// <summary>The asset's UUID, as given.</summary>
        public string AssetUuid { get; }

        /// <summary>Creates the media.</summary>
        /// <param name="assetUuid">The asset's UUID.</param>
        /// <exception cref="EyePopException">Kind <see cref="ErrorKind.InvalidConfig"/>: <paramref name="assetUuid"/> is null, empty or blank.</exception>
        public Asset(string assetUuid)
        {
            AssetUuid = string.IsNullOrWhiteSpace(assetUuid)
                ? throw new EyePopException(ErrorKind.InvalidConfig, "an asset source needs an asset UUID")
                : assetUuid;
        }
    }

    /// <summary>Bytes the SDK sends to the pipeline.</summary>
    public sealed record Upload : Member
    {
        /// <summary>The media type of the content, such as <c>image/jpeg</c> or <c>video/mp4</c>.</summary>
        public string ContentType { get; }

        /// <summary>The bytes to send.</summary>
        public UploadContent Content { get; }

        /// <summary>Creates the media.</summary>
        /// <param name="contentType">The media type of the content.</param>
        /// <param name="content">The bytes to send.</param>
        /// <exception cref="EyePopException">Kind <see cref="ErrorKind.InvalidConfig"/>: <paramref name="contentType"/> is null, empty or blank, or <paramref name="content"/> is null.</exception>
        public Upload(string contentType, UploadContent content)
        {
            ContentType = string.IsNullOrWhiteSpace(contentType)
                ? throw new EyePopException(ErrorKind.InvalidConfig, "an upload needs a content type")
                : contentType;
            Content = content ?? throw new EyePopException(ErrorKind.InvalidConfig, "an upload needs content");
        }
    }

    /// <summary>Several members the ability sees together, in order.</summary>
    public sealed record Group : Media
    {
        /// <summary>The members, in the order the ability sees them. This is a copy of the list given.</summary>
        public IReadOnlyList<Member> Members { get; }

        /// <summary>Creates the media.</summary>
        /// <param name="members">The members, in the order the ability sees them.</param>
        /// <exception cref="EyePopException">Kind <see cref="ErrorKind.InvalidConfig"/>: <paramref name="members"/> is null or empty, or holds a null.</exception>
        public Group(IReadOnlyList<Member> members)
        {
            Members = members is null || members.Count == 0 || members.Any(m => m is null)
                ? throw new EyePopException(ErrorKind.InvalidConfig, "a group needs members, none of them null")
                : members.ToArray();
        }
    }
}

/// <summary>Options for one <see cref="Source"/>. They replace the pop's defaults for that source.</summary>
/// <param name="Params">Parameter values for inference components of the pop, for this source only.</param>
/// <param name="Roi">A region that crops every frame before inference. Coordinates are source pixels.</param>
/// <param name="Camera">Calibration of the camera that made the source.</param>
/// <param name="Fps">How often a video or live stream is processed, as a fraction string: <c>1/1</c> is one frame per second. Null processes every frame.</param>
/// <param name="Live">True for a live source. A Pipeline holds one live source at a time: a second one is refused with <c>live_source_open</c>.</param>
public sealed record SourceOptions(
    IReadOnlyList<ComponentParams>? Params = null,
    Roi? Roi = null,
    Camera? Camera = null,
    string? Fps = null,
    bool Live = false)
{
    // No public mode option yet: the core carries the preempt rule so that a language that adds one behaves the same.
    internal bool Preempt { get; init; }
}

/// <summary>What to process, and the options to process it with. Pass it to <see cref="Pipeline.Run(Source)"/>.</summary>
public sealed record Source
{
    /// <summary>What to process.</summary>
    public Media Media { get; }

    /// <summary>The options for this source; the defaults when none were given.</summary>
    public SourceOptions Options { get; }

    /// <summary>Creates the source.</summary>
    /// <param name="media">What to process.</param>
    /// <param name="options">The options, or null for none.</param>
    /// <exception cref="EyePopException">Kind <see cref="ErrorKind.InvalidConfig"/>: <paramref name="media"/> is null.</exception>
    public Source(Media media, SourceOptions? options = null)
    {
        Media = media ?? throw new EyePopException(ErrorKind.InvalidConfig, "a source needs media");
        Options = options ?? new SourceOptions();
    }
}
