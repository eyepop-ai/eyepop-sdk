using System.Text.Json.Nodes;
using EyePop.Protocol;
using Xunit;

namespace EyePop.Tests;

/// <summary>The values a caller builds, written without naming <c>Raw</c>.</summary>
public class BuiltValuesTests
{
    private static readonly Dictionary<string, (JsonNode Value, string Expected)> Built = new()
    {
        ["a rectangle"] = (new RoiRectangle(1.5, 2, 30, 40).ToJson(), """{"type":"rectangle","x":1.5,"y":2,"width":30,"height":40}"""),
        ["a contour"] = (new RoiContour([new RoiContourPoint(1.5, 2)]).ToJson(), """{"type":"contour","points":[{"x":1.5,"y":2}]}"""),
        ["a camera, at every level"] = (
            new Camera(
                new CameraIntrinsics(0.75, 1.25, 0.5, 0.5),
                Distortion: new CameraDistortion(K1: 0.125),
                Extrinsics: new CameraExtrinsics(new CameraExtrinsicsRotation(1, 0, 0, 0), new CameraExtrinsicsTranslation(0, 0, 2.5))).ToJson(),
            """
            {
              "intrinsics": {"fx": 0.75, "fy": 1.25, "cx": 0.5, "cy": 0.5},
              "distortion": {"k1": 0.125},
              "extrinsics": {"rotation": {"w": 1, "x": 0, "y": 0, "z": 0}, "translation": {"x": 0, "y": 0, "z": 2.5}}
            }
            """),
        ["source defaults"] = (
            new SourceDefaults(new Camera(HfovDegrees: 90), "1/2", new RoiRectangle(0, 0, 30, 40)).ToJson(),
            """{"camera":{"hfovDegrees":90},"fps":"1/2","roi":{"type":"rectangle","x":0,"y":0,"width":30,"height":40}}"""),
        ["component params"] = (
            new ComponentParams(1, new JsonObject { ["prompt"] = "a dog" }).ToJson(),
            """{"componentId":1,"values":{"prompt":"a dog"}}"""),
    };

    public static TheoryData<string> BuiltNames() => new(Built.Keys);

    [Theory]
    [MemberData(nameof(BuiltNames))]
    public void A_built_value_encodes_to_its_typed_members(string what)
    {
        var (actual, expected) = Built[what];

        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(expected), actual), actual.ToJsonString());
    }
}
