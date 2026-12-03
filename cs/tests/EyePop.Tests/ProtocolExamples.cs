namespace EyePop.Tests;

/// <summary>The shared protocol example files, copied next to the test assembly.</summary>
internal static class ProtocolExamples
{
    public static string Folder(params string[] subfolders) =>
        Path.Combine(new[] { AppContext.BaseDirectory, "protocol-examples" }.Concat(subfolders).ToArray());

    /// <summary>Theory rows: the names of the example files in a folder that start with a prefix.</summary>
    public static IEnumerable<object[]> FileNames(string folder, string prefix) =>
        Directory.GetFiles(folder, prefix + "*.json").Select(f => new object[] { Path.GetFileName(f) });
}
