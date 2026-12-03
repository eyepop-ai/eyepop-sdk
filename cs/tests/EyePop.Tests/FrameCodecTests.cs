using System.Buffers.Binary;
using System.Text;
using System.Text.Json.Nodes;
using EyePop.Core;
using EyePop.Protocol;
using Xunit;

namespace EyePop.Tests;

public class FrameCodecTests
{
    private static readonly string Valid = Path.Combine(AppContext.BaseDirectory, "protocol-examples", "valid");

    public static IEnumerable<object[]> Files(string prefix) =>
        Directory.GetFiles(Valid, prefix + "*.json").Select(f => new object[] { Path.GetFileName(f) });

    public static IEnumerable<object[]> CommandFiles() => Files("command-");
    public static IEnumerable<object[]> MessageFiles() => Files("message-");

    private static string Text(string file) => File.ReadAllText(Path.Combine(Valid, file));

    [Theory]
    [MemberData(nameof(CommandFiles))]
    public void Every_example_command_encodes_to_a_text_frame_with_the_same_json(string file)
    {
        var command = Command.FromJson(JsonNode.Parse(Text(file)));

        var frame = Assert.IsType<TextFrame>(FrameCodec.Encode(command));

        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(Text(file)), JsonNode.Parse(frame.Text)));
    }

    private static readonly string UploadFrames = Path.Combine(AppContext.BaseDirectory, "protocol-examples", "uploadFrames.json");

    public static IEnumerable<object[]> UploadFrameCases() =>
        JsonNode.Parse(File.ReadAllText(UploadFrames))!.AsArray().Select(c => new object[] { c!["name"]!.GetValue<string>() });

    [Theory]
    [MemberData(nameof(UploadFrameCases))]
    public void An_upload_frame_has_the_layout_of_its_case_in_the_shared_fixture(string name)
    {
        var c = JsonNode.Parse(File.ReadAllText(UploadFrames))!.AsArray().Single(x => x!["name"]!.GetValue<string>() == name)!;
        var media = Convert.FromHexString(c["media"]!.GetValue<string>());

        var frame = c["kind"]!.GetValue<string>() == "chunk"
            ? FrameCodec.Chunk(media)
            : FrameCodec.Combined(SetSource.FromJson(c["header"]), media);

        var bytes = Assert.IsType<BinaryFrame>(frame).Bytes.ToArray();
        if (c["kind"]!.GetValue<string>() == "chunk")
        {
            Assert.Equal(Convert.FromHexString(c["frame"]!.GetValue<string>()), bytes);
            return;
        }
        var length = BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(1, 4));
        var header = bytes[5..(bytes.Length - media.Length)];
        Assert.Equal(0x02, bytes[0]);
        Assert.Equal(header.Length, length);
        // Key order and spacing belong to each serializer, so the header is compared as JSON.
        Assert.True(JsonNode.DeepEquals(c["header"], JsonNode.Parse(header)));
        Assert.Equal(media, bytes[(5 + length)..]);
    }

    public static IEnumerable<object[]> ReconnectFiles() =>
        Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "protocol-examples", "invalid"), "message-reconnect*.json")
            .Select(f => new object[] { Path.GetFileName(f) });

    [Theory]
    [MemberData(nameof(ReconnectFiles))]
    public void A_message_only_the_sdk_makes_is_skipped_as_unknown_when_the_server_sends_it(string file)
    {
        var text = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "protocol-examples", "invalid", file));

        var decoded = FrameCodec.Decode(new TextFrame(text));

        Assert.IsType<UnknownMessage>(Assert.IsType<Decoded.Ok>(decoded).Message);
    }

    [Fact]
    public void The_known_tags_are_the_tags_of_the_message_union()
    {
        var schemas = Path.Combine(AppContext.BaseDirectory, "protocol", "schema");
        string Read(string name) => File.ReadAllText(Path.Combine(schemas, name));
        var tags = JsonNode.Parse(Read("message.json"))!["oneOf"]!.AsArray()
            .Select(variant => JsonNode.Parse(Read(variant!["$ref"]!.GetValue<string>()))!["properties"]!["type"]!["const"]!.GetValue<string>());

        Assert.Equal(tags.Order(StringComparer.Ordinal), MessageWire.KnownTags.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void A_message_type_the_sdk_does_not_know_decodes_as_unknown()
    {
        var decoded = FrameCodec.Decode(new TextFrame("""{"type":"from-the-future","id":"s1"}"""));

        Assert.IsType<UnknownMessage>(Assert.IsType<Decoded.Ok>(decoded).Message);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("")]
    [InlineData("[1,2]")]
    [InlineData("42")]
    [InlineData("""{"id":"s1"}""")]
    [InlineData("""{"type":7}""")]
    [InlineData("""{"type":"end","id":"s1"}""")]
    [InlineData("""{"type":"send","id":"s1","credit":"many"}""")]
    [InlineData("""{"type":"error","id":"s1"}""")]
    public void A_frame_that_is_not_a_message_or_a_known_type_missing_fields_is_malformed(string text) =>
        Assert.IsType<Decoded.Malformed>(FrameCodec.Decode(new TextFrame(text)));

    [Fact]
    public void A_binary_frame_from_the_server_is_malformed() =>
        Assert.IsType<Decoded.Malformed>(FrameCodec.Decode(new BinaryFrame(new byte[] { 1, 2, 3 })));

    [Fact]
    public void A_message_nested_a_few_hundred_levels_deep_is_not_malformed()
    {
        var nested = new string('[', 500) + new string(']', 500);

        var decoded = FrameCodec.Decode(new TextFrame($$"""{"type":"from-the-future","extra":{{nested}}}"""));

        Assert.IsType<UnknownMessage>(Assert.IsType<Decoded.Ok>(decoded).Message);
    }

    [Fact]
    public void Nesting_beyond_what_the_parser_allows_is_malformed_not_a_crash()
    {
        var deep = new string('[', 100_000) + new string(']', 100_000);

        Assert.IsType<Decoded.Malformed>(FrameCodec.Decode(new TextFrame(deep)));
    }

    [Fact]
    public void Decode_never_throws_on_mutated_truncated_or_oversized_frames()
    {
        var random = new Random(20241125);
        var samples = Directory.GetFiles(Valid, "message-*.json").Select(File.ReadAllText).ToList();
        var frames = new List<Frame> { new TextFrame(new string('x', 4_000_000)), new BinaryFrame(Array.Empty<byte>()) };
        foreach (var sample in samples)
        {
            for (var cut = 0; cut < sample.Length; cut += 3)
            {
                frames.Add(new TextFrame(sample[..cut]));
            }
            for (var i = 0; i < 200; i++)
            {
                var chars = sample.ToCharArray();
                chars[random.Next(chars.Length)] = (char)random.Next(0, 0x250);
                frames.Add(new TextFrame(new string(chars)));
            }
        }

        foreach (var frame in frames)
        {
            var decoded = Record.Exception(() => FrameCodec.Decode(frame));
            Assert.Null(decoded);
        }
    }
}
