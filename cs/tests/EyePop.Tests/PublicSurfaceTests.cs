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
                "Ability", "Asset", "Config", "ErrorKind", "EyePopException", "EyePopServiceCollectionExtensions", "GraphFormat", "Group", "Handler", "Media",
                "Member", "Params", "Pipeline", "PipelineState", "PipelineStatus", "Pop", "PopComponent", "PopDepthMap", "RawComponent", "Run", "Sdk",
                "Source", "Upload", "Url",
            },
            exported);
    }

    [Fact]
    public void ConnectAsync_is_one_method_whose_arguments_after_the_pop_are_optional() =>
        Assert.Equal(["Pop pop, Config config?, IEnumerable`1 handlers?, CancellationToken cancellationToken?"], Signatures(nameof(Pipeline.ConnectAsync)));

    [Fact]
    public void RunOnce_is_one_method_whose_arguments_after_the_source_are_optional() =>
        Assert.Equal(["Pop pop, Source source, Config config?, IEnumerable`1 handlers?"], Signatures(nameof(Pipeline.RunOnce)));

    [Fact]
    public void Every_public_CancellationToken_is_named_cancellationToken()
    {
        var names = Exported()
            .SelectMany(type => type.GetMethods())
            .SelectMany(method => method.GetParameters())
            .Where(parameter => parameter.ParameterType == typeof(CancellationToken))
            .Select(parameter => parameter.Name)
            .Distinct();

        Assert.Equal(["cancellationToken"], names);
    }

    private static IEnumerable<string> Signatures(string name) =>
        typeof(Pipeline).GetMethods()
            .Where(method => method.Name == name)
            .Select(method => string.Join(", ", method.GetParameters().Select(p => $"{p.ParameterType.Name} {p.Name}{(p.IsOptional ? "?" : "")}")));
}
