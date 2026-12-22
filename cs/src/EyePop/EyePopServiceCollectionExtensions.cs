using Microsoft.Extensions.DependencyInjection;

namespace EyePop;

/// <summary>Registers the SDK with Microsoft.Extensions.DependencyInjection.</summary>
public static class EyePopServiceCollectionExtensions
{
    /// <summary>Registers <paramref name="config"/> as a singleton, so a service that connects a <see cref="Pipeline"/> can take a <see cref="Config"/> in its constructor.</summary>
    /// <param name="services">The collection to add to.</param>
    /// <param name="config">The configuration, or null to read every value from the environment when a Pipeline connects.</param>
    /// <returns><paramref name="services"/>, for chaining.</returns>
    public static IServiceCollection AddEyePop(this IServiceCollection services, Config? config = null) =>
        services.AddSingleton(config ?? new Config());
}
