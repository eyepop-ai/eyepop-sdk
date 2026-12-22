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
                "Ability", "Config", "ErrorKind", "EyePopException", "EyePopServiceCollectionExtensions", "GraphFormat", "Handler", "Media", "Media+Asset", "Media+Group",
                "Media+Member", "Media+Upload", "Media+Url", "Pipeline", "PipelineState", "PipelineStatus", "Pop", "PopComponent", "PopDepthMap", "RawComponent", "Run", "Sdk",
                "Source", "SourceOptions", "UploadContent",
            },
            exported);
    }

    [Fact]
    public void ConnectAsync_takes_the_handlers_alone_or_a_Config_the_handlers_and_a_token() =>
        Assert.Equal(["Pop, Handler[]", "Pop, Config, Handler[], CancellationToken"], Overloads(nameof(Pipeline.ConnectAsync)));

    [Fact]
    public void RunOnce_takes_the_handlers_alone_or_a_Config_and_the_handlers() =>
        Assert.Equal(["Pop, Source, Handler[]", "Pop, Source, Config, Handler[]"], Overloads(nameof(Pipeline.RunOnce)));

    private static IEnumerable<string> Overloads(string name) =>
        typeof(Pipeline).GetMethods()
            .Where(method => method.Name == name)
            .OrderBy(method => method.GetParameters().Length)
            .Select(method => string.Join(", ", method.GetParameters().Select(parameter => parameter.ParameterType.Name)));
}
