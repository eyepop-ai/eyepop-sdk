using System.Text.Json.Nodes;
using EyePop.Protocol;

namespace EyePop.Examples;

public static class PopFile
{
    /// <summary>
    /// Reads a pop from the JSON the EyePop API takes: a list of <c>components</c>, and optionally <c>postTransform</c>, <c>defaults</c> and
    /// <c>depthMap</c>. Each component is sent as it is written.
    /// </summary>
    public static Pop Parse(string json)
    {
        try
        {
            if (JsonNode.Parse(json) is not JsonObject pop || pop["components"] is not JsonArray components)
            {
                throw new ExampleFailure("the pop needs a list of components");
            }
            RefuseUnknown(pop, "", "components", "postTransform", "defaults", "depthMap");
            return new Pop(components.Select(component => new RawComponent(component!.AsObject())).ToArray())
            {
                PostTransform = pop["postTransform"]?.GetValue<string>(),
                Defaults = pop["defaults"] is { } defaults ? SourceDefaults.FromJson(defaults) : null,
                DepthMap = pop["depthMap"] is { } depthMap ? DepthMapOf(depthMap.AsObject()) : null,
            };
        }
        catch (Exception e) when (e is EyePopException or FormatException or InvalidOperationException or NullReferenceException)
        {
            throw new ExampleFailure($"the pop is not a valid pop: {e.Message}");
        }
    }

    private static PopDepthMap DepthMapOf(JsonObject depthMap)
    {
        RefuseUnknown(depthMap, "depthMap.", "ability", "abilityUuid", "toWorld");
        if (depthMap.ContainsKey("ability") == depthMap.ContainsKey("abilityUuid"))
        {
            throw new ExampleFailure("the pop needs one of ability and abilityUuid in its depthMap");
        }
        return new PopDepthMap((depthMap["ability"] ?? depthMap["abilityUuid"])!.GetValue<string>(), depthMap["toWorld"]?.GetValue<bool>());
    }

    private static void RefuseUnknown(JsonObject json, string path, params string[] known)
    {
        if (json.Select(member => member.Key).Except(known).FirstOrDefault() is { } unknown)
        {
            throw new ExampleFailure($"the pop has an unknown member: {path}{unknown}");
        }
    }
}
