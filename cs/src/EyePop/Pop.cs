using System.Text.Json.Nodes;
using EyePop.Core;
using EyePop.Protocol;

namespace EyePop;

/// <summary>One component of a <see cref="Pop"/>: an <see cref="Ability"/> or a <see cref="RawComponent"/>.</summary>
public abstract record PopComponent
{
    private protected PopComponent() { }

    internal abstract Protocol.PopComponent ToWire();
}

/// <summary>Runs one ability, named by its alias, such as <c>eyepop.person:latest</c>, or by its UUID.</summary>
public sealed record Ability : PopComponent
{
    /// <summary>The ability's alias or its UUID.</summary>
    public string Name { get; }

    /// <summary>
    /// Parameters for the ability, or null for none. A value is null, a string, a bool, a number, a <see cref="JsonNode"/>, a
    /// <see cref="System.Text.Json.JsonElement"/>, or a list or a string-keyed dictionary of these.
    /// </summary>
    /// <exception cref="EyePopException">Kind <see cref="ErrorKind.InvalidConfig"/>: a value is of another type, or a number is not finite.</exception>
    public IReadOnlyDictionary<string, object?>? Params
    {
        get;
        init
        {
            _ = ToJson(value);
            field = value;
        }
    }

    /// <summary>The component's id, which <see cref="ComponentParams.ComponentId"/> names to set parameters for one source.</summary>
    public long? Id { get; init; }

    /// <summary>Names an ability.</summary>
    /// <param name="Name">The ability's alias with its tag, such as <c>eyepop.person:latest</c>, or its UUID: 32 hex digits, with or without dashes.</param>
    /// <param name="Params">Parameters for the ability. See <see cref="Params"/> for the values it takes.</param>
    /// <param name="Id">The component's id.</param>
    /// <exception cref="EyePopException">Kind <see cref="ErrorKind.InvalidConfig"/>: <paramref name="Name"/> is neither an alias with a tag nor a UUID, or a parameter value is refused.</exception>
    public Ability(string Name, IReadOnlyDictionary<string, object?>? Params = null, long? Id = null)
    {
        _ = AbilityName.ToWire(Name);
        this.Name = Name;
        this.Params = Params;
        this.Id = Id;
    }

    internal override Protocol.PopComponent ToWire()
    {
        var (ability, uuid) = AbilityName.ToWire(Name);
        return new InferenceComponent(ability, uuid, ToJson(Params), Id);
    }

    private static JsonObject? ToJson(IReadOnlyDictionary<string, object?>? parameters) =>
        parameters is null ? null : ParamValues.ToJson(parameters);
}

/// <summary>A component written as JSON, for one the SDK does not type, such as tracking, a contour finder, or an inference component with a <c>forward</c> tree.</summary>
public sealed record RawComponent : PopComponent
{
    /// <summary>The component's JSON. The SDK sends it unchanged. A Pipeline copies it when it takes the pop, and refuses one that holds a value JSON cannot hold, such as NaN.</summary>
    public JsonObject Json { get; }

    /// <summary>Creates the component.</summary>
    /// <param name="Json">The component's JSON, with its kind in <c>type</c>.</param>
    /// <exception cref="EyePopException">Kind <see cref="ErrorKind.InvalidConfig"/>: <paramref name="Json"/> is null, has no text in <c>type</c>, or repeats a member.</exception>
    public RawComponent(JsonObject Json)
    {
        _ = TypeOf(Json);
        this.Json = Json;
    }

    internal override Protocol.PopComponent ToWire() => new Protocol.RawComponent(TypeOf(Json), (JsonObject)Json.DeepClone());

    private static string TypeOf(JsonObject json)
    {
        try
        {
            if (json?["type"] is JsonValue type && type.TryGetValue<string>(out var text) && !string.IsNullOrWhiteSpace(text))
            {
                return text;
            }
        }
        catch (ArgumentException)
        {
            throw new EyePopException(ErrorKind.InvalidConfig, "a raw component repeats a member");
        }
        throw new EyePopException(ErrorKind.InvalidConfig, "a raw component needs its kind in \"type\"");
    }
}

/// <summary>The depth ability that makes the frame-level depth map for world coordinates.</summary>
public sealed record PopDepthMap
{
    /// <summary>The depth ability's alias or its UUID.</summary>
    public string Ability { get; }

    /// <summary>When true, each prediction also carries the depth map, with its world-coordinate point cloud.</summary>
    public bool? ToWorld { get; init; }

    /// <summary>Names the depth ability.</summary>
    /// <param name="Ability">The depth ability's alias with its tag, or its UUID, as <see cref="EyePop.Ability"/> takes it.</param>
    /// <param name="ToWorld">Whether each prediction also carries the depth map.</param>
    /// <exception cref="EyePopException">Kind <see cref="ErrorKind.InvalidConfig"/>: <paramref name="Ability"/> is neither an alias with a tag nor a UUID.</exception>
    public PopDepthMap(string Ability, bool? ToWorld = null)
    {
        _ = AbilityName.ToWire(Ability);
        this.Ability = Ability;
        this.ToWorld = ToWorld;
    }

    internal Protocol.PopDepthMap ToWire()
    {
        var (ability, uuid) = AbilityName.ToWire(Ability);
        return new Protocol.PopDepthMap(ability, uuid, ToWorld);
    }
}

/// <summary>What a Pipeline runs: its components, and options for the whole pop.</summary>
public sealed record Pop
{
    /// <summary>The components to run.</summary>
    public IReadOnlyList<PopComponent> Components { get; }

    /// <summary>A JSONata expression the pipeline applies to the result before it returns it.</summary>
    public string? PostTransform { get; init; }

    /// <summary>Source options every source of this pop takes, unless the source sets its own.</summary>
    public SourceDefaults? Defaults { get; init; }

    /// <summary>The depth ability whose frame-level map feeds world coordinates.</summary>
    public PopDepthMap? DepthMap { get; init; }

    /// <summary>Creates the pop.</summary>
    /// <param name="Components">The components to run.</param>
    /// <exception cref="EyePopException">Kind <see cref="ErrorKind.InvalidConfig"/>: <paramref name="Components"/> is null or holds a null.</exception>
    public Pop(params PopComponent[] Components)
    {
        this.Components = Components is null || Components.Any(c => c is null)
            ? throw new EyePopException(ErrorKind.InvalidConfig, "a pop needs components, none of them null")
            : Components.ToArray();
    }

    internal Protocol.Pop ToWire() => Taken.Pop(this);
}
