namespace EyePop;

/// <summary>A video or a livestream to run, with its options, set with <c>with</c>, such as <c>media with { Live = true }</c>.</summary>
public sealed record Media : SourceOptions
{
    internal string Address { get; private init; } = "";

    private Media()
    {
    }

    /// <summary>A video or a livestream at an address that EyePop reads, such as <c>rtsp://front-door</c>.</summary>
    public static Media FromUrl(string address) => new() { Address = address };
}
