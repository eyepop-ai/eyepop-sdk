using Xunit;

namespace EyePop.Tests;

public class PublicSurfaceTests
{
    private static IEnumerable<Type> Exported() => typeof(Client).Assembly.GetExportedTypes().Where(type => type.Namespace?.StartsWith("EyePop") == true);

    // The pure core, the state machine and the frame codec are internal: a caller names only the values below.
    [Fact]
    public void The_public_types_in_the_EyePop_namespace_are_the_values_and_nothing_of_the_core()
    {
        var exported = Exported()
            .Where(type => type.Namespace == "EyePop")
            .Select(type => type.FullName![("EyePop.".Length)..])
            .Order(StringComparer.Ordinal);

        Assert.Equal(
            new[]
            {
                "Client", "Config", "ConfigArgs", "ErrorKind", "EyePopException", "GraphFormat", "Job", "Media", "Media+Asset", "Media+Group", "Media+Member", "Media+Upload",
                "Media+Url", "Pipeline", "PipelineState", "PipelineStatus", "Queued", "Reconnected", "Reconnecting", "Source", "SourceOptions", "UploadContent",
            },
            exported);
    }

    // FromEnvironment builds a Config and Pipeline.ConnectAsync takes it: there is no second way in.
    [Fact]
    public void Config_has_no_public_factory_besides_FromEnvironment()
    {
        var factories = typeof(Config).GetMethods().Where(method => method.IsStatic && method.ReturnType == typeof(Config));

        Assert.Equal(new[] { nameof(Config.FromEnvironment) }, factories.Select(method => method.Name));
        Assert.DoesNotContain(typeof(Config).GetConstructors(), constructor => constructor.IsPublic);
    }

    [Fact]
    public void Pipeline_has_one_public_ConnectAsync()
    {
        var connects = typeof(Pipeline).GetMethods().Where(method => method.Name == nameof(Pipeline.ConnectAsync));

        Assert.Single(connects);
    }
}
