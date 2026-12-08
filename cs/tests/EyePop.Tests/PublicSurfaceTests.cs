using Xunit;

namespace EyePop.Tests;

public class PublicSurfaceTests
{
    private static IEnumerable<Type> Exported() => typeof(Sdk).Assembly.GetExportedTypes().Where(type => type.Namespace?.StartsWith("EyePop") == true);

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
                "Config", "ConfigArgs", "ErrorKind", "EyePopException", "GraphFormat", "Media", "Media+Asset", "Media+Group", "Media+Member", "Media+Upload",
                "Media+Url", "Pipeline", "PipelineState", "PipelineStatus", "Queued", "Reconnected", "Reconnecting", "Run", "Sdk", "Source", "SourceOptions", "UploadContent",
            },
            exported);
    }

    [Fact]
    public void Config_has_no_public_factory_besides_FromEnvironment()
    {
        var factories = typeof(Config).GetMethods().Where(method => method.IsStatic && method.ReturnType == typeof(Config));

        Assert.Equal(new[] { nameof(Config.FromEnvironment) }, factories.Select(method => method.Name).Distinct());
        Assert.DoesNotContain(typeof(Config).GetConstructors(), constructor => constructor.IsPublic);
    }

    [Fact]
    public void Pipeline_has_one_public_ConnectAsync()
    {
        var connects = typeof(Pipeline).GetMethods().Where(method => method.Name == nameof(Pipeline.ConnectAsync));

        Assert.Single(connects);
    }
}
