using System.Text.Json.Nodes;
using EyePop.Protocol;
using Xunit;
using static EyePop.Tests.Refusal;
using static EyePop.Tests.Rig;

namespace EyePop.Tests;

/// <summary>A pop and a source are checked and copied in the call that takes them.</summary>
public class TakenAtTheCallTests
{
    private static readonly TimeSpan Soon = TimeSpan.FromSeconds(5);
    private static readonly Media Image = new Media.Url("https://example.com/a.jpg");

    private static JsonObject NotJson() => new() { ["type"] = "x", ["a"] = double.NaN };

    private static JsonObject Nested(int levels)
    {
        var json = new JsonObject { ["type"] = "x" };
        for (var i = 0; i < levels; i++) json = new JsonObject { ["type"] = "x", ["a"] = json };
        return json;
    }

    public static TheoryData<string> PopNames() => new(Pops.Keys);
    public static TheoryData<string> SourceNames() => new(Sources.Keys);

    private static readonly Dictionary<string, Func<Pop>> Pops = new()
    {
        ["raw component"] = () => new Pop(new RawComponent(NotJson())),
        ["raw component nested too deeply"] = () => new Pop(new RawComponent(Nested(2_000))),
        ["defaults"] = () => new Pop { Defaults = new SourceDefaults(MotionThreshold: double.PositiveInfinity) },
        ["defaults raw"] = () => new Pop { Defaults = new SourceDefaults(Raw: NotJson()) },
        ["depth map"] = () => new Pop { DepthMap = new PopDepthMap("d", Raw: NotJson()) },
    };

    private static readonly Dictionary<string, Func<SourceOptions>> Sources = new()
    {
        ["params"] = () => new(Params: [new ComponentParams(1, NotJson())]),
        ["null params"] = () => new(Params: [null!]),
        ["null param values"] = () => new(Params: [new ComponentParams(1, null!)]),
        ["roi"] = () => new(Roi: new RoiRectangle(double.NaN, 0, 1, 1)),
        ["roi contour"] = () => new(Roi: new RoiContour([new RoiContourPoint(0, double.NegativeInfinity)])),
        ["camera"] = () => new(Camera: new Camera(HfovDegrees: double.NaN)),
    };

    [Theory]
    [MemberData(nameof(PopNames))]
    public async Task ConnectAsync_refuses_a_pop_JSON_cannot_hold_before_it_connects(string name)
    {
        var rig = new Rig();

        var error = await Assert.ThrowsAsync<EyePopException>(() => Pipeline.ConnectAsync(Pops[name](), LocalConfig, rig.Deps()).WaitAsync(Soon));

        Assert.Equal((ErrorKind.InvalidConfig, 0), (error.Kind, rig.Sockets.Attempts));
    }

    [Theory]
    [MemberData(nameof(PopNames))]
    public async Task SetPopAsync_refuses_a_pop_JSON_cannot_hold_and_keeps_its_socket(string name)
    {
        var (pipeline, socket) = await new Rig().Open();

        var error = await Assert.ThrowsAsync<EyePopException>(() => pipeline.SetPopAsync(Pops[name]()).WaitAsync(Soon));

        Assert.Equal((ErrorKind.InvalidConfig, false), (error.Kind, socket.Disposed));
        await pipeline.CloseAsync();
    }

    [Theory]
    [MemberData(nameof(SourceNames))]
    public async Task Run_refuses_a_source_JSON_cannot_hold(string name)
    {
        var (pipeline, socket) = await new Rig().Open();

        Assert.Equal(ErrorKind.InvalidConfig, KindOf(() => pipeline.Run(new Source(Image, Sources[name]()))));

        Assert.False(socket.Disposed);
        await pipeline.CloseAsync();
    }

    [Theory]
    [MemberData(nameof(SourceNames))]
    public async Task RunOnce_gives_its_reader_the_refusal_of_a_source_JSON_cannot_hold(string name)
    {
        var rig = new Rig();
        var run = rig.RunOnce(new Source(Image, Sources[name]()));

        var error = await Assert.ThrowsAsync<EyePopException>(() => run.DrainAsync().WaitAsync(Soon));

        Assert.Equal((ErrorKind.InvalidConfig, 0), (error.Kind, rig.Sockets.Attempts));
    }

    /// <summary>Options with a caller-owned list or JSON object in every place that takes one, and the change to each.</summary>
    private static (Roi Roi, Camera Camera, ComponentParams[] Params, PopDepthMap DepthMap, JsonObject Raw, Action Change) Mutable()
    {
        var changes = new List<Action>();
        JsonObject Raw()
        {
            var json = new JsonObject { ["kept"] = 1 };
            changes.Add(() => json["late"] = 1);
            return json;
        }
        var points = new List<RoiContourPoint> { new(1, 1, Raw()) };
        changes.Add(() => points.Add(new RoiContourPoint(9, 9)));
        var parameters = new ComponentParams[] { new(1, Raw(), Raw()) };
        changes.Add(() => parameters[0] = new ComponentParams(99, new JsonObject()));
        var camera = new Camera(
            new CameraIntrinsics(1, 1, 0.5, 0.5, Raw()), null, new CameraDistortion(Raw: Raw()),
            new CameraExtrinsics(new CameraExtrinsicsRotation(1, 0, 0, 0, Raw()), new CameraExtrinsicsTranslation(0, 0, 0, Raw()), Raw()), Raw());
        return (new RoiContour(points, Raw()), camera, parameters, new PopDepthMap("d", Raw: Raw()), Raw(), () => changes.ForEach(change => change()));
    }

    private static async Task<(string First, string Resent)> SentBeforeAndAfter(Rig rig, FakeSocket socket, string type, int index, Action change)
    {
        var first = (await socket.SentOfType(type, index)).ToJsonString();
        change();
        socket.Close(1001, "going away");
        var again = await rig.ReconnectAsync();
        return (first, (await again.SentOfType(type)).ToJsonString());
    }

    [Theory]
    [InlineData("rectangle")]
    [InlineData("contour")]
    public async Task A_source_the_caller_changes_after_Run_is_resent_as_it_was(string roi)
    {
        var rig = new Rig();
        var (pipeline, socket) = await rig.Open();
        var given = Mutable();
        var rectangle = new JsonObject();
        var run = pipeline.Run(new Source(Image, new SourceOptions(given.Params, roi == "contour" ? given.Roi : new RoiRectangle(0, 0, 1, 1, rectangle), given.Camera)));
        var draining = run.DrainAsync();

        var (first, resent) = await SentBeforeAndAfter(rig, socket, "setSource", 0, () => { given.Change(); rectangle["late"] = 1; });

        Assert.Contains("kept", first);
        Assert.Equal(first, resent);
        await pipeline.CloseAsync();
        await draining;
    }

    [Fact]
    public async Task A_group_the_caller_changes_after_Run_is_resent_as_it_was()
    {
        var rig = new Rig();
        var (pipeline, socket) = await rig.Open();
        var members = new List<Media.Member> { new Media.Url("https://example.com/a.jpg") };
        var run = pipeline.Run(new Source(new Media.Group(members)));
        var draining = run.DrainAsync();

        var (first, resent) = await SentBeforeAndAfter(rig, socket, "setSource", 0, () => members.Add(new Media.Url("https://example.com/b.jpg")));

        Assert.Equal(first, resent);
        await pipeline.CloseAsync();
        await draining;
    }

    [Fact]
    public async Task A_pop_the_caller_changes_after_SetPopAsync_is_resent_as_it_was()
    {
        var rig = new Rig();
        var (pipeline, socket) = await rig.Open();
        var given = Mutable();
        var setPop = pipeline.SetPopAsync(new Pop { Defaults = new SourceDefaults(given.Camera, Roi: given.Roi, Raw: given.Raw), DepthMap = given.DepthMap });
        await Answer(socket, "setPop", 1);
        await setPop;
        var draining = pipeline.Run(Url).DrainAsync();

        var first = (await socket.SentOfType("setPop", 1))["pop"]!.ToJsonString();
        given.Change();
        socket.Close(1001, "going away");
        var again = await rig.ReconnectAsync();

        Assert.Contains("kept", first);
        Assert.Equal(first, (await again.SentOfType("setPop"))["pop"]!.ToJsonString());
        await pipeline.CloseAsync();
        await draining;
    }

    [Fact]
    public async Task What_the_caller_changes_after_RunOnce_returns_is_not_sent()
    {
        var rig = new Rig();
        var given = Mutable();
        var pop = new Pop { Defaults = new SourceDefaults(Raw: given.Raw) };
        await using var run = Pipeline.RunOnce(pop, new Source(Image, new SourceOptions(given.Params, given.Roi, given.Camera)), [], () => (LocalConfig, rig.Deps()));

        given.Change();

        var socket = await rig.Sockets.Socket(0);
        await Answer(socket, "setPop");
        Assert.DoesNotContain("late", (await socket.SentOfType("setSource")).ToJsonString());
    }

    [Fact]
    public async Task What_the_caller_changes_after_calling_ConnectAsync_is_not_resent()
    {
        var rig = new Rig();
        var given = Mutable();
        var connecting = Pipeline.ConnectAsync(new Pop { Defaults = new SourceDefaults(Raw: given.Raw) }, LocalConfig, rig.Deps());

        given.Change();

        var socket = await rig.Sockets.Socket(0);
        await Answer(socket, "setPop");
        await using var pipeline = await connecting;
        var draining = pipeline.Run(Url).DrainAsync();
        socket.Close(1001, "going away");
        var again = await rig.ReconnectAsync();
        Assert.DoesNotContain("late", (await again.SentOfType("setPop")).ToJsonString());
        await pipeline.CloseAsync();
        await draining;
    }

    [Fact]
    public async Task The_bytes_of_an_upload_are_not_copied()
    {
        var rig = new Rig();
        var bytes = new byte[] { 1, 2, 3 };
        await using var run = rig.RunOnce(new Source(new Media.Upload("image/jpeg", UploadContent.FromBytes(bytes))));

        bytes[2] = 9;

        var socket = await rig.Sockets.Socket(0);
        await Answer(socket, "setPop");
        await Eventually.True(() => socket.Sent.OfType<Core.BinaryFrame>().Any());
        Assert.Equal(new byte[] { 1, 2, 9 }, socket.Sent.OfType<Core.BinaryFrame>().Single().Bytes.ToArray()[^3..]);
    }
}
