namespace EyePop;

/// <summary>A video or a livestream to run, with its options, set with <c>with</c>, such as <c>media with { Live = true }</c>.</summary>
public sealed record Media : SourceOptions
{
    internal string Address { get; private init; } = "";

    internal string? Path { get; private init; }

    internal Stream? Stream { get; private init; }

    private Media()
    {
    }

    /// <summary>A video or a livestream at an address that EyePop reads, such as <c>rtsp://front-door</c>.</summary>
    public static Media FromUrl(string address) => new() { Address = address };

    /// <summary>A video in a file, read and uploaded while it runs.</summary>
    public static Media FromFile(string path) => new() { Path = path };

    /// <summary>A video read from a stream and uploaded while it runs. The stream stays yours to dispose.</summary>
    /// <remarks>A failed try starts again from the same position if the stream can seek, and is not repeated once a stream that cannot has been read from.</remarks>
    public static Media FromStream(Stream stream) => new() { Stream = stream };
}
