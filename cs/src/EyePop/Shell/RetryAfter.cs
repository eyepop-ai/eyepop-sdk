using System.Globalization;

namespace EyePop.Shell;

internal static class RetryAfter
{
    /// <summary>
    /// A Retry-After value is seconds or an IMF-fixdate (the "r" format, exactly), either with surrounding spaces and tabs ignored. Anything else is no hint: the caller still backs off.
    /// The core caps the result, so a hostile value cannot stall a Pipeline.
    /// </summary>
    public static TimeSpan? Parse(string? value, DateTimeOffset now)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }
        var text = value.Trim(' ', '\t');
        if (text.All(char.IsAsciiDigit))
        {
            var largest = TimeSpan.MaxValue.TotalSeconds / 2;
            return TimeSpan.FromSeconds(long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var seconds) ? Math.Min(seconds, largest) : largest);
        }
        // "r" parses any case and a wrong weekday; the contract takes only the text RFC 9110 writes.
        return DateTimeOffset.TryParseExact(text, "r", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
            && date.ToString("r", CultureInfo.InvariantCulture) == text
            ? (date > now ? date - now : TimeSpan.Zero)
            : null;
    }
}
