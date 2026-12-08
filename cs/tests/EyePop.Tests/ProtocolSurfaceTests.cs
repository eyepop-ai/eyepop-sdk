using System.Text.Json.Nodes;
using EyePop.Protocol;
using Xunit;

namespace EyePop.Tests;

public class ProtocolSurfaceTests
{
    // The tests see the assembly's internals, so only the exported types say what a caller can name.
    private static string[] Exported() =>
        typeof(Sdk).Assembly.GetExportedTypes()
            .Where(type => type.Namespace == "EyePop.Protocol")
            .Select(type => type.Name)
            .Order(StringComparer.Ordinal)
            .ToArray();

    [Fact]
    public void The_exported_protocol_types_are_exactly_the_ones_the_generator_marked_public()
    {
        Assert.Equal(PublicTypes.Names.Order(StringComparer.Ordinal), Exported());
    }

    [Fact]
    public void Every_type_on_the_public_list_is_generated_public()
    {
        var listed = JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "protocol", "public.json")))!
            .AsArray()
            .Select(file => char.ToUpperInvariant(file!.GetValue<string>()[0]) + file.GetValue<string>()[1..]);

        Assert.Empty(listed.Except(PublicTypes.Names));
    }
}
