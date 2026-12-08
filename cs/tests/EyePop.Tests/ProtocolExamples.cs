namespace EyePop.Tests;

internal static class ProtocolExamples
{
    public static string Folder(params string[] subfolders) =>
        Path.Combine(new[] { AppContext.BaseDirectory, "protocol-examples" }.Concat(subfolders).ToArray());

    public static IEnumerable<object[]> FileNames(string folder, string prefix) =>
        Directory.GetFiles(folder, prefix + "*.json").Select(f => new object[] { Path.GetFileName(f) });
}
