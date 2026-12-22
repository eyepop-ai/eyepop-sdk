using System.Collections;
using System.Text.Json;
using System.Text.Json.Nodes;
using EyePop.Protocol;

namespace EyePop;

/// <summary>Turns parameter values into JSON. It takes only types with one obvious JSON form, so nothing is sent in a form the caller did not choose.</summary>
internal static class ParamValues
{
    public static JsonObject ToJson(IEnumerable<KeyValuePair<string, object?>> values) => Members(values, path: "", depth: 1);

    private static JsonNode? ToNode(object? value, string path, int depth) => value switch
    {
        null => null,
        string text => JsonValue.Create(text),
        bool flag => JsonValue.Create(flag),
        sbyte or byte or short or ushort or int or uint or long => JsonValue.Create(Convert.ToInt64(value)),
        ulong number => JsonValue.Create(number),
        decimal number => JsonValue.Create(number),
        float number => float.IsFinite(number) ? JsonValue.Create(number) : throw NotJson(path),
        double number => double.IsFinite(number) ? JsonValue.Create(number) : throw NotJson(path),
        JsonNode node => Copy(node, path),
        JsonElement element => Copy(element, path),
        // As a sequence of numbers it would be sent in a form no ability reads.
        byte[] => throw Refused(path, "is a byte array: pass a base64 string"),
        // A collection that holds itself would never end, and the server reads no deeper than this.
        IEnumerable when depth >= WireRules.MaxDepth => throw Refused(path, "is nested too deeply"),
        IEnumerable<KeyValuePair<string, object?>> members => Members(members, path + ".", depth + 1),
        IDictionary members when members.Keys.Cast<object>().All(key => key is string) =>
            Members(members.Keys.Cast<string>().Select(key => KeyValuePair.Create(key, members[key])), path + ".", depth + 1),
        IEnumerable items and not IDictionary => new JsonArray(items.Cast<object?>().Select((item, i) => ToNode(item, $"{path}[{i}]", depth + 1)).ToArray()),
        _ => throw Refused(path, $"is a {value.GetType().Name}: use a string, a bool, a number, a JsonNode, or a list or a string-keyed dictionary of these"),
    };

    private static JsonObject Members(IEnumerable<KeyValuePair<string, object?>> members, string path, int depth) =>
        new(members.Select(m => KeyValuePair.Create(m.Key, ToNode(m.Value, path + m.Key, depth))));

    private static JsonNode? Copy(JsonNode node, string path)
    {
        try
        {
            // Writing it finds a value JSON cannot hold, such as NaN, here and not when the pop is sent.
            _ = node.ToJsonString();
            return node.DeepClone();
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or NotSupportedException or JsonException)
        {
            throw NotJson(path);
        }
    }

    private static JsonNode? Copy(JsonElement element, string path) =>
        element.ValueKind == JsonValueKind.Undefined ? throw NotJson(path) : JsonNode.Parse(element.GetRawText());

    private static EyePopException NotJson(string path) => Refused(path, "holds a value JSON cannot hold");

    // Names the parameter and never its value, which could be a secret.
    private static EyePopException Refused(string path, string why) => new(ErrorKind.InvalidConfig, $"the parameter {path} {why}");
}
