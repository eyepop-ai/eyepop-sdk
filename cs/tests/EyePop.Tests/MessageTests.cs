using System.Text.Json.Nodes;
using EyePop.Protocol;
using Xunit;

namespace EyePop.Tests;

public class MessageTests
{
    private static readonly string Valid = ProtocolExamples.Folder("sdk", "valid");

    public static IEnumerable<object[]> ReconnectingFiles() => ProtocolExamples.FileNames(Valid, "reconnecting-");
    public static IEnumerable<object[]> ReconnectedFiles() => ProtocolExamples.FileNames(Valid, "reconnected-");
    public static IEnumerable<object[]> QueuedFiles() => ProtocolExamples.FileNames(Valid, "queued-");
    public static IEnumerable<object[]> RetryingFiles() => ProtocolExamples.FileNames(Valid, "retrying-");
    public static IEnumerable<object[]> FailedFiles() => ProtocolExamples.FileNames(Valid, "failed-");

    private static JsonNode Example(string file) => JsonNode.Parse(File.ReadAllText(Path.Combine(Valid, file)))!;

    private static EyePopException ErrorOf(JsonNode cause) => new(
        Enum.GetValues<ErrorKind>().Single(k => k.ToWire() == cause["kind"]!.GetValue<string>()),
        "unused",
        cause["status"]?.GetValue<int>(),
        cause["closeCode"]?.GetValue<int>(),
        cause["errorCode"]?.GetValue<string>());

    [Theory]
    [MemberData(nameof(ReconnectingFiles))]
    public void Reconnecting_is_a_run_message_that_writes_the_example_json(string file)
    {
        var example = Example(file);

        RunMessage message = new ReconnectingMessage(ErrorOf(example["cause"]!).ToCause(), example["attempt"]!.GetValue<int>(), example["delay"]!.GetValue<long>());

        Assert.True(JsonNode.DeepEquals(example, message.ToJson()));
    }

    [Theory]
    [MemberData(nameof(ReconnectedFiles))]
    public void Reconnected_is_a_run_message_that_writes_the_example_json(string file)
    {
        RunMessage message = new ReconnectedMessage();

        Assert.True(JsonNode.DeepEquals(Example(file), message.ToJson()));
    }

    [Theory]
    [MemberData(nameof(QueuedFiles))]
    public void Queued_is_a_run_message_that_writes_the_example_json(string file)
    {
        var example = Example(file);

        RunMessage message = new QueuedMessage(example["position"]!.GetValue<long>(), example["waiting"]!.GetValue<long>());

        Assert.True(JsonNode.DeepEquals(example, message.ToJson()));
    }

    [Theory]
    [MemberData(nameof(RetryingFiles))]
    public void Retrying_is_a_run_message_that_writes_the_example_json(string file)
    {
        var example = Example(file);

        RunMessage message = new RetryingMessage(
            Enum.Parse<RetryingMessageReason>(example["reason"]!.GetValue<string>(), ignoreCase: true),
            example["attempt"]!.GetValue<long>(),
            example["delay"]!.GetValue<long>(),
            example["errorCode"]?.GetValue<string>(),
            example["message"]?.GetValue<string>());

        Assert.True(JsonNode.DeepEquals(example, message.ToJson()));
    }

    [Theory]
    [MemberData(nameof(FailedFiles))]
    public void A_failed_event_made_from_an_SDK_error_writes_the_example_json(string file)
    {
        var example = Example(file);

        Assert.True(JsonNode.DeepEquals(example, new FailedEvent(ErrorOf(example["cause"]!).ToCause()).ToJson()));
    }
}
