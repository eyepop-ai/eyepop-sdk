using System.Text.RegularExpressions;

namespace EyePop.Core;

/// <summary>Reads the one name a caller gives an ability. The server keeps an alias and a UUID in separate fields.</summary>
internal static class AbilityName
{
    // `$` would also match before a trailing line break.
    private static readonly Regex Uuid = new(@"^(?:[0-9a-fA-F]{32}|[0-9a-fA-F]{8}(?:-[0-9a-fA-F]{4}){3}-[0-9a-fA-F]{12})\z", RegexOptions.CultureInvariant);

    /// <summary>The name in the field it is sent in, unchanged. The other field is null.</summary>
    /// <exception cref="EyePopException">Kind <see cref="ErrorKind.InvalidConfig"/>: the name is neither an alias with a tag nor a UUID.</exception>
    public static (string? Ability, string? AbilityUuid) ToWire(string? name) => name switch
    {
        not null when name.Contains(':') => (name, null),
        not null when Uuid.IsMatch(name) => (null, name),
        _ => throw new EyePopException(ErrorKind.InvalidConfig, "an ability that is not a UUID needs a tag: add one, such as eyepop.person:latest"),
    };
}
