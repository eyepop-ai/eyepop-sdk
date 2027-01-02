using System.Collections.Frozen;

namespace EyePop;

internal static class LocalFile
{
    public const string UntypedVideo = "video/*";
    private const string FileScheme = "file:";

    private static readonly FrozenDictionary<string, string> ContentTypes =
        new Dictionary<string, string>
        {
            [".jpg"] = "image/jpeg",
            [".jpeg"] = "image/jpeg",
            [".png"] = "image/png",
            [".webp"] = "image/webp",
            [".gif"] = "image/gif",
            [".bmp"] = "image/bmp",
            [".tif"] = "image/tiff",
            [".tiff"] = "image/tiff",
            [".heic"] = "image/heic",
            [".heif"] = "image/heif",
            [".avif"] = "image/avif",
            [".mp4"] = "video/mp4",
            [".m4v"] = "video/x-m4v",
            [".mov"] = "video/quicktime",
            [".mkv"] = "video/x-matroska",
            [".webm"] = "video/webm",
            [".avi"] = "video/x-msvideo",
            [".ts"] = "video/mp2t",
            [".mpg"] = "video/mpeg",
            [".mpeg"] = "video/mpeg",
            [".3gp"] = "video/3gpp",
            [".flv"] = "video/x-flv",
        }.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);

    public static string PathOf(string source)
    {
        if (!source.StartsWith(FileScheme, StringComparison.OrdinalIgnoreCase))
            return source;
        var afterScheme = source[FileScheme.Length..];
        var startsWithTwoSlashes = afterScheme.StartsWith("//", StringComparison.Ordinal);
        var startsWithThreeSlashes = afterScheme.StartsWith("///", StringComparison.Ordinal);
        var afterSlashes = startsWithTwoSlashes ? afterScheme[2..] : afterScheme;
        var namesADrive = afterSlashes.Length >= 2 && char.IsAsciiLetter(afterSlashes[0]) && afterSlashes[1] == ':';
        if (startsWithTwoSlashes && !startsWithThreeSlashes && !namesADrive)
            return afterSlashes;
        var fileAddress = startsWithTwoSlashes ? source : $"file://{afterScheme}";
        return Uri.TryCreate(fileAddress, UriKind.Absolute, out var parsed) ? parsed.LocalPath : source;
    }

    public static async Task<byte[]> ReadAsync(
        string writtenPath, Func<string, Stream> openFile, CancellationToken cancellationToken)
    {
        var path = PathOf(writtenPath);
        try
        {
            using var file = openFile(path);
            return await ReadToEndAsync(file, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception failure) when (IsUnreadable(failure))
        {
            throw new EyePopException(ErrorCode.FileUnreadable, innerException: failure);
        }
    }

    public static async Task<byte[]> ReadToEndAsync(Stream stream, CancellationToken cancellationToken)
    {
        using var buffer = new MemoryStream();
        await stream.CopyToAsync(buffer, cancellationToken).ConfigureAwait(false);
        return buffer.ToArray();
    }

    public static string ContentTypeOf(string path)
    {
        var extension = Path.GetExtension(path);
        return ContentTypes.GetValueOrDefault(extension, UntypedVideo);
    }

    public static bool IsUnreadable(Exception failure) =>
        failure is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException;
}
