using System.Text.Json.Nodes;
using EyePop.Protocol;

namespace EyePop;

/// <summary>One component of a <see cref="Pop"/>: an <see cref="Ability"/> or a <see cref="RawComponent"/>.</summary>
public abstract record PopComponent
{
    private protected PopComponent() { }

    internal abstract Protocol.PopComponent ToWire();
}

/// <summary>Runs one ability, named by its alias, such as <c>eyepop.person:latest</c>, or by its UUID with <see cref="FromUuid"/>.</summary>
public sealed record Ability : PopComponent
{
    /// <summary>The ability's alias, or null when it is named by <see cref="Uuid"/>.</summary>
    public string? Name { get; private init; }

    /// <summary>The ability's UUID, or null when it is named by <see cref="Name"/>.</summary>
    public string? Uuid { get; private init; }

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

    /// <summary>Names an ability by its alias.</summary>
    /// <param name="Name">The alias, such as <c>eyepop.person:latest</c>.</param>
    /// <param name="Params">Parameters for the ability. See <see cref="Params"/> for the values it takes.</param>
    /// <param name="Id">The component's id.</param>
    /// <exception cref="EyePopException">Kind <see cref="ErrorKind.InvalidConfig"/>: <paramref name="Name"/> is null, empty or blank, or a parameter value is refused.</exception>
    public Ability(string Name, IReadOnlyDictionary<string, object?>? Params = null, long? Id = null)
        : this(Params, Id) => this.Name = NonBlank(Name, "an ability needs a name");

    private Ability(IReadOnlyDictionary<string, object?>? parameters, long? id)
    {
        Params = parameters;
        Id = id;
    }

    /// <summary>Names an ability by its UUID.</summary>
    /// <param name="uuid">The ability's UUID.</param>
    /// <param name="Params">Parameters for the ability. See <see cref="Params"/> for the values it takes.</param>
    /// <param name="Id">The component's id.</param>
    /// <exception cref="EyePopException">Kind <see cref="ErrorKind.InvalidConfig"/>: <paramref name="uuid"/> is null, empty or blank, or a parameter value is refused.</exception>
    public static Ability FromUuid(string uuid, IReadOnlyDictionary<string, object?>? Params = null, long? Id = null) =>
        new(Params, Id) { Uuid = NonBlank(uuid, "an ability needs a UUID") };

    internal override Protocol.PopComponent ToWire() => new InferenceComponent(Name, Uuid, ToJson(Params), Id);

    private static JsonObject? ToJson(IReadOnlyDictionary<string, object?>? parameters) =>
        parameters is null ? null : ParamValues.ToJson(parameters);

    private static string NonBlank(string value, string refusal) =>
        string.IsNullOrWhiteSpace(value) ? throw new EyePopException(ErrorKind.InvalidConfig, refusal) : value;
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
