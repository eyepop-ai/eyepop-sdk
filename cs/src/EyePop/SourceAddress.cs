using System.Text.RegularExpressions;

namespace EyePop;

internal static partial class SourceAddress
{
    public static bool IsPath(string address) =>
        !SchemeLongerThanADriveLetter().IsMatch(address) || address.StartsWith("file:", StringComparison.OrdinalIgnoreCase);

    public static bool IsLivestream(Media media) => media.Live == true || LivestreamScheme().IsMatch(media.Address);

    [GeneratedRegex("^[a-z][a-z0-9+.-]+:", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SchemeLongerThanADriveLetter();

    [GeneratedRegex("^(rtsp|rtmp)s?:", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex LivestreamScheme();
}
