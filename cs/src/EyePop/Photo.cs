namespace EyePop;

/// <summary>A photo to run, with its options, set with <c>with</c>, such as <c>photo with { Roi = roi }</c>.</summary>
public sealed record Photo : SourceOptions
{
    internal byte[]? Bytes { get; private init; }

    internal string? Path { get; private init; }

    private Photo()
    {
    }

    /// <summary>A photo in memory, such as the bytes of a JPEG.</summary>
    public static Photo FromBytes(byte[] bytes) => new() { Bytes = bytes };

    /// <summary>A photo in a file, read when it runs.</summary>
    public static Photo FromFile(string path) => new() { Path = path };
}
