using System.Reflection;

namespace EyePop;

/// <summary>The EyePop SDK. Make one, share it between threads and keep it for as long as the app runs.</summary>
public class EyePopClient
{
    /// <summary>The package's release version, such as <c>5.0.0-dev.3</c>, without the commit suffix the build appends.</summary>
    public static string Version =>
        typeof(EyePopClient).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!
            .InformationalVersion.Split('+')[0];

    internal Settings Settings { get; }

    /// <summary>Takes what <paramref name="options"/> leaves unset from the environment, such as <c>EYEPOP_API_KEY</c>, then from the defaults.</summary>
    public EyePopClient(EyePopOptions? options = null)
        : this(options, Environment.GetEnvironmentVariable)
    {
    }

    internal EyePopClient(EyePopOptions? options, Func<string, string?> readEnvironment) =>
        Settings = Settings.From(options ?? new EyePopOptions(), readEnvironment);
}
