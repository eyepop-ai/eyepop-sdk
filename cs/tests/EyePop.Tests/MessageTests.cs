using System.Text.Json.Nodes;
using EyePop.Protocol;
using Xunit;

namespace EyePop.Tests;

public class MessageTests
{
    private static readonly string Valid = Path.Combine(AppContext.BaseDirectory, "protocol-examples", "sdk", "valid");

    public static IEnumerable<object[]> Files(string prefix) =>
        Directory.GetFiles(Valid, prefix + "*.json").Select(f => new object[] { Path.GetFileName(f) });

    public static IEnumerable<object[]> ReconnectingFiles() => Files("reconnecting-");
    public static IEnumerable<object[]> ReconnectedFiles() => Files("reconnected-");

    private static JsonNode Example(string file) => JsonNode.Parse(File.ReadAllText(Path.Combine(Valid, file)))!;

    [Theory]
    [MemberData(nameof(ReconnectingFiles))]
    public void Reconnecting_is_a_job_message_that_writes_the_example_json(string file)
    {
        var example = Example(file);
        var cause = example["cause"]!;
        var kind = Enum.GetValues<ErrorKind>().Single(k => k.ToWire() == cause["kind"]!.GetValue<string>());
        var exception = new EyePopException(
            kind,
            "unused",
            cause["status"]?.GetValue<int>(),
            cause["closeCode"]?.GetValue<int>(),
            cause["error"]?.GetValue<string>());

        JobMessage message = new Reconnecting(exception, example["attempt"]!.GetValue<int>(), TimeSpan.FromMilliseconds(example["delay"]!.GetValue<long>()));

        Assert.True(JsonNode.DeepEquals(example, message.ToJson()));
    }

    [Theory]
    [MemberData(nameof(ReconnectedFiles))]
    public void Reconnected_is_a_job_message_that_writes_the_example_json(string file)
    {
        JobMessage message = new Reconnected();

        Assert.True(JsonNode.DeepEquals(Example(file), message.ToJson()));
    }
}
