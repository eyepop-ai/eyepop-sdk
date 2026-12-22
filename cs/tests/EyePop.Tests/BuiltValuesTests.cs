using System.Text.Json.Nodes;
using EyePop.Protocol;
using Xunit;

namespace EyePop.Tests;

/// <summary>The values a caller builds, written without naming <c>Raw</c>.</summary>
public class BuiltValuesTests
{
    [Fact]
    public void A_rectangle_encodes_to_its_typed_members() =>
        Encodes("""{"type":"rectangle","x":1.5,"y":2,"width":30,"height":40}""", new RoiRectangle(1.5, 2, 30, 40).ToJson());

    [Fact]
    public void A_contour_encodes_to_its_points() =>
        Encodes("""{"type":"contour","points":[{"x":1.5,"y":2}]}""", new RoiContour([new RoiContourPoint(1.5, 2)]).ToJson());

    [Fact]
    public void A_camera_encodes_to_its_typed_members_at_every_level()
    {
        var camera = new Camera(
            new CameraIntrinsics(0.75, 1.25, 0.5, 0.5),
            Distortion: new CameraDistortion(K1: 0.125),
            Extrinsics: new CameraExtrinsics(new CameraExtrinsicsRotation(1, 0, 0, 0), new CameraExtrinsicsTranslation(0, 0, 2.5)));

        Encodes(
            """
            {
              "intrinsics": {"fx": 0.75, "fy": 1.25, "cx": 0.5, "cy": 0.5},
              "distortion": {"k1": 0.125},
              "extrinsics": {"rotation": {"w": 1, "x": 0, "y": 0, "z": 0}, "translation": {"x": 0, "y": 0, "z": 2.5}}
            }
            """,
            camera.ToJson());
    }

    [Fact]
    public void Source_defaults_encode_to_the_members_that_are_set()
    {
        var defaults = new SourceDefaults(new Camera(HfovDegrees: 90), "1/2", new RoiRectangle(0, 0, 30, 40));

        Encodes(
            """{"camera":{"hfovDegrees":90},"fps":"1/2","roi":{"type":"rectangle","x":0,"y":0,"width":30,"height":40}}""",
            defaults.ToJson());
    }

    [Fact]
    public void Component_params_encode_to_their_id_and_values()
    {
        var parameters = new ComponentParams(1, new JsonObject { ["prompt"] = "a dog" });

        Encodes("""{"componentId":1,"values":{"prompt":"a dog"}}""", parameters.ToJson());
    }

    private static void Encodes(string expected, JsonNode actual) =>
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(expected), actual), actual.ToJsonString());
}
