using System.Collections.Frozen;

namespace EyePop;

internal static class LocalFile
{
    public const string UntypedVideo = "video/*";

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

    public static string PathOf(string source) =>
        source.StartsWith("file://", StringComparison.OrdinalIgnoreCase) && Uri.TryCreate(source, UriKind.Absolute, out var fileAddress)
            ? fileAddress.LocalPath
            : source;

    public static string ContentTypeOf(string path)
    {
        var extension = Path.GetExtension(path);
        return ContentTypes.GetValueOrDefault(extension, UntypedVideo);
    }

    public static bool IsUnreadable(Exception failure) =>
        failure is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException;
}
