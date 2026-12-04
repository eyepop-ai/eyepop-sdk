using System.Numerics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using EyePop.Protocol;
using Xunit;

namespace EyePop.Tests;

public class ProtocolDecodingTests
{
    private static readonly string Examples = Path.Combine(AppContext.BaseDirectory, "protocol-examples");

    private const string Cases = "decoding.json";

    public static IEnumerable<object[]> CaseNames() => BehaviorFixtures.Names(Cases);

    [Fact]
    public void The_decoding_cases_are_found()
    {
        // An independent count catches a case the loader dropped; the floor catches cases deleted from the file.
        var listed = BehaviorFixtures.Raw(Cases).Split("\"union\"").Length - 1;
        Assert.Equal(listed, BehaviorFixtures.Load(Cases).Count);
        Assert.True(listed >= 100, $"found only {listed} cases");
    }

    [Theory]
    [MemberData(nameof(CaseNames))]
    public void A_decoding_case_has_its_stated_outcome(string name) => BehaviorFixtures.Replay(Cases, name, Problem);

    private static string? Problem(JsonNode c)
    {
        var text = c["file"] is { } file
            ? File.ReadAllText(Path.Combine(Examples, file.GetValue<string>()))
            : c["text"]!.GetValue<string>();
        var options = new JsonDocumentOptions { MaxDepth = int.MaxValue };
        var data = JsonNode.Parse(text, documentOptions: options);
        var (unknown, decoded) = c["union"]!.GetValue<string>() == "command"
            ? Result(Command.Decode(data))
            : Result(MessageWire.Decode(data));
        var encoded = JsonNode.Parse(decoded.ToJsonString(), documentOptions: options)!;
        var variant = unknown ? "Unknown" : encoded["type"]!.GetValue<string>();
        if (variant != c["variant"]!.GetValue<string>())
        {
            return $"decoded to {variant}, want {c["variant"]}";
        }
        using var input = JsonDocument.Parse(text, options);
        if (Unchanged(encoded, input.RootElement, text) != c["unchanged"]!.GetValue<bool>())
        {
            return $"encoded {encoded.ToJsonString()}, want unchanged = {c["unchanged"]}";
        }
        if (c["keeps"] is { } keeps && !encoded.ToJsonString().Contains(keeps.GetValue<string>()))
        {
            return $"encoded {encoded.ToJsonString()}, want it to contain {keeps}";
        }
        return null;
    }

    private static (bool, JsonNode) Result(Command command) => (command is UnknownCommand, command.ToJson());

    private static (bool, JsonNode) Result(IMessage message) => (message is UnknownMessage, message.ToJson());

    private static bool Unchanged(JsonNode encoded, JsonElement input, string text)
    {
        try
        {
            return Same(encoded, input);
        }
        catch (InvalidOperationException) when (HoldsALoneSurrogate(text))
        {
            return false;
        }
    }

    private static bool HoldsALoneSurrogate(string text)
    {
        var reader = new Utf8JsonReader(Encoding.UTF8.GetBytes(text), new JsonReaderOptions { MaxDepth = int.MaxValue });
        while (reader.Read())
        {
            if (reader.TokenType is not (JsonTokenType.String or JsonTokenType.PropertyName)) continue;
            try
            {
                reader.GetString();
            }
            catch (InvalidOperationException)
            {
                return true;
            }
        }
        return false;
    }

    private static bool Same(JsonNode? a, JsonElement b) => (a, b.ValueKind) switch
    {
        (JsonObject x, JsonValueKind.Object) => LastWins(b) is var y
            && x.Count == y.Count
            && x.All(p => y.TryGetValue(p.Key, out var v) && Same(p.Value, v)),
        (JsonArray x, JsonValueKind.Array) => x.Count == b.GetArrayLength() && x.Zip(b.EnumerateArray()).All(p => Same(p.First, p.Second)),
        (JsonValue x, JsonValueKind.Number) when x.GetValueKind() == JsonValueKind.Number =>
            Canonical(x.ToJsonString()) == Canonical(b.GetRawText()),
        _ => b.ValueKind is not (JsonValueKind.Object or JsonValueKind.Array) && JsonNode.DeepEquals(a, JsonValue.Create(b)),
    };

    private static Dictionary<string, JsonElement> LastWins(JsonElement obj) =>
        obj.EnumerateObject().GroupBy(p => p.Name).ToDictionary(g => g.Key, g => g.Last().Value);

    private static string Canonical(string number)
    {
        var parts = number.Split('e', 'E');
        var exponent = parts.Length > 1 ? BigInteger.Parse(parts[1]) : BigInteger.Zero;
        var sign = parts[0].StartsWith('-') ? "-" : "";
        var decimals = parts[0].TrimStart('-').Split('.');
        var fraction = decimals.Length > 1 ? decimals[1] : "";
        var digits = (decimals[0] + fraction).TrimStart('0');
        if (digits.Length == 0)
        {
            return "0";
        }
        var significant = digits.TrimEnd('0');
        exponent += digits.Length - significant.Length - fraction.Length;
        return $"{sign}{significant}e{exponent}";
    }

    [Fact]
    public void A_field_set_to_null_is_removed_from_the_retained_json()
    {
        var source = (SetSource)Command.Decode(JsonNode.Parse("""{"type":"setSource","id":"s1","url":"u"}"""));

        var changed = source with { Url = null, AssetUuid = "a" };

        Assert.True(JsonNode.DeepEquals(changed.ToJson(), JsonNode.Parse("""{"type":"setSource","id":"s1","assetUuid":"a"}""")));
    }

    [Fact]
    public void Decoded_json_is_a_snapshot_of_the_input()
    {
        var input = JsonNode.Parse("""{"type":"result","id":"r1","extra":{"status":"original"}}""")!;
        var message = MessageWire.Decode(input);

        input["extra"]!["status"] = "changed";

        Assert.Equal("original", message.ToJson()["extra"]!["status"]!.GetValue<string>());
    }

    private static PredictionMessage DecodePrediction(string example) =>
        Assert.IsType<PredictionMessage>(MessageWire.Decode(JsonNode.Parse(File.ReadAllText(Path.Combine(Examples, example)))));

    [Fact]
    public void A_prediction_with_a_value_that_cannot_be_read_keeps_that_value_in_its_raw_json()
    {
        var prediction = DecodePrediction("invalid/message-prediction-objects-not-array.json").Prediction;

        Assert.Null(prediction.Objects);
        Assert.Equal("person", prediction.Raw!["objects"]!["classLabel"]!.GetValue<string>());
        Assert.Equal(1, prediction.Raw["futureField"]!.GetValue<int>());
    }

    [Fact]
    public void A_prediction_that_can_be_read_has_its_typed_members()
    {
        var prediction = DecodePrediction("valid/message-prediction-detector.json").Prediction;

        Assert.Equal("person", prediction.Objects![0].ClassLabel);
    }

    [Fact]
    public void A_nan_double_keeps_every_field()
    {
        var known = MessageWire.Decode(new JsonObject { ["type"] = "credit", ["id"] = "c1", ["bytes"] = 1, ["extra"] = JsonValue.Create(double.NaN) });
        var unknown = MessageWire.Decode(new JsonObject { ["type"] = "credit", ["id"] = "c1", ["bytes"] = JsonValue.Create(double.NaN) });

        Assert.True(double.IsNaN(((Credit)known).Raw!["extra"]!.GetValue<double>()));
        Assert.Equal(3, ((UnknownMessage)unknown).Raw.Count);
    }

    [Fact]
    public void A_lone_surrogate_key_decodes_to_unknown_keeping_every_field()
    {
        var message = MessageWire.Decode(new JsonObject { ["type"] = "credit", ["id"] = "c1", ["bytes"] = 1, ["\ud800"] = 1 });

        Assert.Equal(4, Assert.IsType<UnknownMessage>(message).Raw.Count);
    }

    [Theory]
    [InlineData("""{"type":"credit","id":"c1","bytes":1,"\ud800":1}""", """{"type":"credit","id":"c1","bytes":1,"\uFFFD":1}""")]
    [InlineData("""{"\ud800":1,"type":"credit","id":"c1","bytes":1,"bytes":2}""", """{"\uFFFD":1,"type":"credit","id":"c1","bytes":2}""")]
    [InlineData("""{"type":"credit","id":"\ud800","bytes":1,"bytes":2}""", """{"type":"credit","id":"\uFFFD","bytes":2}""")]
    public void A_lone_surrogate_in_parsed_text_decodes_to_a_readable_unknown(string text, string written)
    {
        var message = Assert.IsType<UnknownMessage>(MessageWire.Decode(JsonNode.Parse(text)));

        Assert.Equal(("credit", written), (message.Raw["type"]!.GetValue<string>(), message.ToJson().ToJsonString()));
    }

    // An object built in memory has no parsed text behind it, so when it is too deep to copy, the decoder has no tree
    // to read and must fall back to an empty unknown.
    [Fact]
    public void An_object_with_no_tree_decodes_to_an_empty_unknown()
    {
        var root = new JsonObject { ["type"] = "credit", ["id"] = "c1", ["bytes"] = 1 };
        var deepest = root;
        for (var level = 0; level <= WireRules.MaxDepth; level++)
        {
            var next = new JsonObject();
            deepest["nested"] = next;
            deepest = next;
        }

        var message = Assert.IsType<UnknownMessage>(MessageWire.Decode(root));

        Assert.Empty(message.Raw);
    }

    [Theory]
    [InlineData("""{"type":"credit","id":"\ufffd","bytes":1,"bytes":2}""")]
    [InlineData("""{"\ud800":1,"type":"credit","id":"c1","bytes":1}""")]
    public void Without_the_element_accessor_a_parsed_object_it_cannot_read_has_no_tree(string text)
    {
        Assert.Null(Wire.Tree(JsonNode.Parse(text), out _, hasUnreadField: false));
    }

    [Fact]
    public void A_lone_surrogate_value_held_in_memory_decodes_to_unknown_keeping_every_field()
    {
        var message = MessageWire.Decode(new JsonObject { ["type"] = "credit", ["id"] = "c1", ["bytes"] = 1, ["note"] = "\ud800" });

        Assert.Equal(4, Assert.IsType<UnknownMessage>(message).Raw.Count);
    }

    [Fact]
    public void A_replacement_character_is_ordinary_text()
    {
        Assert.IsType<Credit>(MessageWire.Decode(JsonNode.Parse("""{"type":"credit","id":"\ufffd","bytes":1,"\ufffd":"\ufffd"}""")));
    }

    [Fact]
    public void A_string_length_counts_code_points()
    {
        Assert.Equal((1, 2), (WireRules.Length("\U0001F600"), WireRules.Length("e\u0301")));
    }

    [Fact]
    public void An_integer_held_as_a_clr_int_is_accepted()
    {
        var input = new JsonObject { ["type"] = "credit", ["id"] = "c1", ["bytes"] = JsonValue.Create(1) };

        Assert.IsType<Credit>(MessageWire.Decode(input));
    }
}
