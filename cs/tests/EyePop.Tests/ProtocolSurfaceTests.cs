using System.Text.Json.Nodes;
using EyePop.Protocol;
using Xunit;

namespace EyePop.Tests;

public class ProtocolSurfaceTests
{
    // The tests see the assembly's internals, so only the exported types say what a caller can name.
    private static string[] Exported() =>
        typeof(Client).Assembly.GetExportedTypes()
            .Where(type => type.Namespace == "EyePop.Protocol")
            .Select(type => type.Name)
            .Order(StringComparer.Ordinal)
            .ToArray();

    // The generator writes `PublicTypes.Names` from the types it marked public, so a type that leaks, or goes missing, fails here.
    [Fact]
    public void The_exported_protocol_types_are_exactly_the_ones_the_generator_marked_public()
    {
        Assert.Equal(PublicTypes.Names.Order(StringComparer.Ordinal), Exported());
    }

    // The generator reads the roots from `public.json`, so this also fails if a root and the generated code part ways.
    [Fact]
    public void Every_public_root_is_generated_public()
    {
        var listed = JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "protocol", "public.json")))!
            .AsArray()
            .Select(file => char.ToUpperInvariant(file!.GetValue<string>()[0]) + file.GetValue<string>()[1..]);

        Assert.Empty(listed.Except(PublicTypes.Names));
    }
}
