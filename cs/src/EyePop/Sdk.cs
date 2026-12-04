using System.Reflection;

namespace EyePop;

/// <summary>Facts about the SDK itself.</summary>
public static class Sdk
{
    /// <summary>The SDK's release version, such as <c>4.0.0-dev.3</c>, without the commit suffix the build appends.</summary>
    public static string Version() =>
        typeof(Sdk).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!
            .InformationalVersion.Split('+')[0];
}
