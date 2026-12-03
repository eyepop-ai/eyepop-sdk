using System.Reflection;

namespace EyePop;

/// <summary>Facts about the SDK itself.</summary>
public static class Client
{
    /// <summary>The SDK's release version, such as <c>4.0.0-dev.3</c>, without the commit suffix the build appends.</summary>
    // The SDK appends "+<commit sha>" to the informational version; the release version is what precedes it.
    public static string Version() =>
        typeof(Client).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!
            .InformationalVersion.Split('+')[0];
}
