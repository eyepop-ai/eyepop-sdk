#nullable enable
using System.Buffers;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace EyePop.Protocol;

internal static class Wire
{
    private static string Show(JsonNode? value)
    {
        try
        {
            return value?.ToJsonString() ?? "null";
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException)
        {
            return "a value JSON cannot hold";
        }
    }

    public static JsonObject Object(JsonNode? value) =>
        value as JsonObject ?? throw new FormatException($"expected an object, got {Show(value)}");

    public static string String(JsonNode? value) =>
        value is JsonValue v && v.TryGetValue<string>(out var text) ? text : throw new FormatException($"expected a string, got {Show(value)}");

    public static long Integer(JsonNode? value)
    {
        if (value is JsonValue v && Whole(v) is { } whole && whole >= WireRules.IntegerMinimum && whole <= WireRules.IntegerMaximum)
        {
            return whole;
        }
        throw new FormatException($"expected an integer from {WireRules.IntegerMinimum} to {WireRules.IntegerMaximum}, got {Show(value)}");
    }

    private static long? Whole(JsonValue v)
    {
        if (v.TryGetValue<JsonElement>(out var element))
        {
            return element.ValueKind == JsonValueKind.Number ? IntegerToken(element.GetRawText()) : null;
        }
        if (v.TryGetValue<long>(out var exact)) return exact;
        if (v.TryGetValue<int>(out var small)) return small;
        if (v.TryGetValue<double>(out var number) && double.IsFinite(number) && Math.Floor(number) == number)
        {
            var whole = new BigInteger(number);
            return whole >= WireRules.IntegerMinimum && whole <= WireRules.IntegerMaximum ? (long)whole : null;
        }
        return null;
    }

    private static long? IntegerToken(string token)
    {
        var sign = token.StartsWith('-') ? "-" : "";
        var body = token.TrimStart('-').ToLowerInvariant();
        var split = body.Split('e');
        var mantissa = split[0].Split('.');
        var fraction = mantissa.Length > 1 ? mantissa[1] : "";
        var digits = (mantissa[0] + fraction).TrimStart('0');
        if (digits.Length == 0) return 0;
        long exponent = 0;
        if (split.Length > 1)
        {
            if (!int.TryParse(split[1], System.Globalization.NumberStyles.AllowLeadingSign, null, out var parsed)) return null;
            exponent = parsed;
        }
        exponent -= fraction.Length;
        var trimmed = digits.TrimEnd('0');
        exponent += digits.Length - trimmed.Length;
        if (exponent < 0 || trimmed.Length + exponent > WireRules.IntegerDigits) return null;
        return long.TryParse(sign + trimmed + new string('0', (int)exponent), out var result) ? result : null;
    }

    public static bool TryNumber(JsonNode? value, out double number)
    {
        number = 0;
        if (value is not JsonValue v) return false;
        if (v.TryGetValue<double>(out number)) return double.IsFinite(number);
        if (v.TryGetValue<long>(out var exact)) { number = exact; return true; }
        if (v.TryGetValue<int>(out var small)) { number = small; return true; }
        return false;
    }

    public static double Number(JsonNode? value) =>
        TryNumber(value, out var number) ? number : throw new FormatException($"expected a number, got {Show(value)}");

    public static bool Boolean(JsonNode? value) =>
        value is JsonValue v && v.TryGetValue<bool>(out var flag) ? flag : throw new FormatException($"expected a boolean, got {Show(value)}");

    public static JsonObject Free(JsonNode? value) => Snapshot(value);

    public static JsonObject Snapshot(JsonNode? value) => (JsonObject)Object(value).DeepClone();

    public static Func<JsonNode?, T> Limit<T>(
        Func<JsonNode?, T> parse,
        double? minimum = null,
        double? exclusiveMinimum = null,
        double? exclusiveMaximum = null,
        int? minLength = null) =>
        value =>
        {
            var parsed = parse(value);
            var outOfRange = parsed is string text
                ? minLength is { } length && WireRules.Length(text) < length
                : Convert.ToDouble(parsed) is var size
                    && ((minimum is { } low && size < low)
                        || (exclusiveMinimum is { } above && size <= above)
                        || (exclusiveMaximum is { } below && size >= below));
            return outOfRange ? throw new FormatException($"{Show(value)} is out of range") : parsed;
        };

    public static void ExactlyOne(JsonObject obj, params string[] keys)
    {
        var present = keys.Count(obj.ContainsKey);
        if (present != 1) throw new FormatException($"expected exactly one of {string.Join(", ", keys)}, got {present}");
    }

    public static void PutNumber(JsonObject result, string key, double number)
    {
        if (result.TryGetPropertyValue(key, out var existing) && TryNumber(existing, out var current) && current == number) return;
        result[key] = number;
    }

    public static Func<JsonNode?, string> Const(string expected) =>
        value => String(value) == expected ? expected : throw new FormatException($"expected \"{expected}\", got {Show(value)}");

    public static Func<JsonNode?, IReadOnlyList<T>> List<T>(Func<JsonNode?, T> item) =>
        value => value is JsonArray array
            ? array.Select(item).ToList()
            : throw new FormatException($"expected an array, got {Show(value)}");

    // One value that cannot be read must not fail the message that holds it: the fallback keeps the raw JSON.
    public static Func<JsonNode?, T> Tolerant<T>(Func<JsonNode?, T> parse, Func<JsonNode?, T> empty) =>
        value =>
        {
            try
            {
                return parse(value);
            }
            catch (FormatException)
            {
                return empty(value);
            }
        };

    public static T Required<T>(JsonObject obj, string key, Func<JsonNode?, T> parse) =>
        obj.TryGetPropertyValue(key, out var value) ? parse(value) : throw new FormatException($"missing {key}");

    public static T? Optional<T>(JsonObject obj, string key, Func<JsonNode?, T> parse) where T : class =>
        obj.TryGetPropertyValue(key, out var value) ? parse(value) : null;

    public static T? OptionalValue<T>(JsonObject obj, string key, Func<JsonNode?, T> parse) where T : struct =>
        obj.TryGetPropertyValue(key, out var value) ? parse(value) : null;

    public static bool TagIs(JsonObject obj, string tag) =>
        obj["type"] is JsonValue v && v.TryGetValue<string>(out var text) && text == tag;

    public static bool Has(JsonObject obj, string key) => obj.ContainsKey(key);

    public static JsonObject Copy(JsonObject? raw) => raw is null ? new JsonObject() : (JsonObject)raw.DeepClone();

    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    public static JsonNode? Tree(JsonNode? value, out bool unicode) => Tree(value, out unicode, HasUnreadField);

    internal static JsonNode? Tree(JsonNode? value, out bool unicode, bool hasUnreadField)
    {
        unicode = true;
        var buffer = new ArrayBufferWriter<byte>();
        try
        {
            using var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { MaxDepth = WireRules.MaxDepth });
            if (value is null) writer.WriteNullValue();
            else value.WriteTo(writer);
            writer.Flush();
        }
        catch (Exception error) when (error is InvalidOperationException or ArgumentException)
        {
            return Copy(value, out unicode, hasUnreadField);
        }
        var scan = Scan(buffer.WrittenSpan);
        if (scan == Read.Clean) return value;
        if (scan == Read.Replaced) return Copy(value, out unicode, hasUnreadField);
        using var document = JsonDocument.Parse(buffer.WrittenMemory, new JsonDocumentOptions { MaxDepth = WireRules.MaxDepth });
        return Rebuild(document.RootElement.Clone());
    }

    private sealed class TooDeep : Exception
    {
    }

    private static JsonNode? Copy(JsonNode? value, out bool unicode, bool hasUnreadField)
    {
        unicode = true;
        try
        {
            return Copy(value, WireRules.MaxDepth, ref unicode, hasUnreadField);
        }
        catch (Exception error) when (error is TooDeep or ArgumentException or InvalidOperationException)
        {
            unicode = true;
            return null;
        }
    }

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_jsonElement")]
    private static extern ref JsonElement? Unread(JsonObject obj);

    // A runtime without the private field throws on every read, so it is probed once.
    private static readonly bool HasUnreadField = ProbeUnreadField();

    private static bool ProbeUnreadField()
    {
        try
        {
            _ = Unread(new JsonObject());
            return true;
        }
        catch (MissingFieldException)
        {
            return false;
        }
    }

    private static JsonNode? Copy(JsonNode? node, int levels, ref bool unicode, bool hasUnreadField)
    {
        switch (node)
        {
            case JsonObject obj when hasUnreadField && Unread(obj) is { } element:
                return Copy(element, levels, ref unicode);
            case JsonObject obj:
                if (levels == 0) throw new TooDeep();
                var properties = new List<KeyValuePair<string, JsonNode?>>(obj.Count);
                foreach (var property in obj)
                {
                    unicode &= Unicode(property.Key);
                    properties.Add(KeyValuePair.Create(property.Key, Copy(property.Value, levels - 1, ref unicode, hasUnreadField)));
                }
                return new JsonObject(properties);
            case JsonArray array:
                if (levels == 0) throw new TooDeep();
                var items = new JsonNode?[array.Count];
                for (var i = 0; i < items.Length; i++) items[i] = Copy(array[i], levels - 1, ref unicode, hasUnreadField);
                return new JsonArray(items);
            case JsonValue leaf when leaf.TryGetValue<JsonElement>(out var element):
                return Copy(element, levels, ref unicode);
            case JsonValue leaf:
                unicode &= !leaf.TryGetValue<string>(out var text) || Unicode(text);
                return leaf.DeepClone();
            default:
                return null;
        }
    }

    private static JsonNode? Copy(JsonElement element, int levels, ref bool unicode)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                if (levels == 0) throw new TooDeep();
                var last = new Dictionary<string, JsonElement>();
                foreach (var property in element.EnumerateObject()) last[Name(property, ref unicode)] = property.Value;
                var properties = new List<KeyValuePair<string, JsonNode?>>(last.Count);
                foreach (var (key, item) in last) properties.Add(KeyValuePair.Create(key, Copy(item, levels - 1, ref unicode)));
                return new JsonObject(properties);
            case JsonValueKind.Array:
                if (levels == 0) throw new TooDeep();
                var items = new List<JsonNode?>();
                foreach (var item in element.EnumerateArray()) items.Add(Copy(item, levels - 1, ref unicode));
                return new JsonArray(items.ToArray());
            case JsonValueKind.String:
                try
                {
                    element.GetString();
                    return JsonValue.Create(element);
                }
                catch (InvalidOperationException)
                {
                    unicode = false;
                    return JsonValue.Create(Unescape(element.GetRawText()));
                }
            default:
                return JsonValue.Create(element);
        }
    }

    private static string Name(JsonProperty property, ref bool unicode)
    {
        try
        {
            return property.Name;
        }
        catch (InvalidOperationException)
        {
            unicode = false;
            return Unescape(property.ToString());
        }
    }

    private static string Unescape(string quoted)
    {
        var text = new StringBuilder();
        for (var i = 1; quoted[i] != '"'; i++)
        {
            if (quoted[i] != '\\')
            {
                text.Append(quoted[i]);
                continue;
            }
            i++;
            if (quoted[i] == 'u')
            {
                text.Append((char)Convert.ToUInt16(quoted.Substring(i + 1, 4), 16));
                i += 4;
            }
            else
            {
                text.Append(quoted[i] switch { 'b' => '\b', 'f' => '\f', 'n' => '\n', 'r' => '\r', 't' => '\t', var other => other });
            }
        }
        return text.ToString();
    }

    private static bool Unicode(string text)
    {
        try
        {
            return StrictUtf8.GetByteCount(text) >= 0;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    private enum Read { Clean, RepeatsAKey, Replaced }

    private static Read Scan(ReadOnlySpan<byte> json)
    {
        var reader = new Utf8JsonReader(json, new JsonReaderOptions { MaxDepth = WireRules.MaxDepth });
        var names = new List<HashSet<string>>();
        var depth = -1;
        var repeats = false;
        while (reader.Read())
        {
            switch (reader.TokenType)
            {
                case JsonTokenType.StartObject:
                    depth++;
                    if (depth == names.Count) names.Add(new HashSet<string>());
                    else names[depth].Clear();
                    break;
                case JsonTokenType.EndObject:
                    depth--;
                    break;
                case JsonTokenType.PropertyName:
                    var name = reader.GetString()!;
                    if (reader.ValueIsEscaped && name.Contains('\uFFFD')) return Read.Replaced;
                    repeats |= !names[depth].Add(name);
                    break;
                case JsonTokenType.String:
                    if (reader.ValueIsEscaped && reader.GetString()!.Contains('\uFFFD')) return Read.Replaced;
                    break;
            }
        }
        return repeats ? Read.RepeatsAKey : Read.Clean;
    }

    private static JsonNode? Rebuild(JsonElement element)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                var last = new Dictionary<string, JsonElement>();
                foreach (var property in element.EnumerateObject()) last[property.Name] = property.Value;
                return new JsonObject(last.Select(property => KeyValuePair.Create(property.Key, Rebuild(property.Value))));
            case JsonValueKind.Array:
                return new JsonArray(element.EnumerateArray().Select(Rebuild).ToArray());
            default:
                return JsonValue.Create(element);
        }
    }
}
