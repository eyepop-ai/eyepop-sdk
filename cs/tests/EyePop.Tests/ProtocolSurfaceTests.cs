using System.Text.Json.Nodes;
using Xunit;

namespace EyePop.Tests;

public class ProtocolSurfaceTests
{
    private static string[] PublicTypes() =>
        JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "protocol", "public.json")))!
            .AsArray()
            .Select(file => char.ToUpperInvariant(file!.GetValue<string>()[0]) + file.GetValue<string>()[1..])
            .ToArray();

    // The tests see the assembly's internals, so only the exported types say what a caller can name.
    private static string[] Exported() =>
        typeof(Client).Assembly.GetExportedTypes()
            .Where(type => type.Namespace == "EyePop.Protocol")
            .Select(type => type.Name)
            .ToArray();

    [Fact]
    public void Every_type_on_the_public_list_is_exported()
    {
        Assert.Empty(PublicTypes().Except(Exported()));
    }

    // A file's inline variants and enums are named from the file's type (`CameraIntrinsics`, `EndReasonWire`), so what
    // the list holds is what an exported name starts with.
    [Fact]
    public void Every_exported_type_belongs_to_a_file_on_the_public_list()
    {
        var listed = PublicTypes();

        Assert.All(Exported(), name => Assert.Contains(listed, file => name.StartsWith(file)));
    }
}
