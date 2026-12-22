using System.Text.Json.Nodes;
using EyePop.Core;
using EyePop.Protocol;

namespace EyePop;

/// <summary>
/// Takes a pop or a source from the caller: copies it, so a later change by the caller is never sent, and writes it once, so a value
/// JSON cannot hold is refused in the caller's own call. Found while sending, it would look like a failed socket and be retried.
/// </summary>
internal static class Taken
{
    public static Protocol.Pop Pop(Pop pop) =>
        Checked("the pop", () => new Protocol.Pop(pop.Components.Select(c => c.ToWire()).ToList(), pop.PostTransform, Copy(pop.Defaults), Copy(pop.DepthMap)), wire => new SetPop("0", wire));

    /// <summary>Upload content is not copied: the caller keeps it unchanged until the Run ends.</summary>
    public static Source Source(Source source) =>
        Checked("the source", () => new Source(source.Media, Copy(source.Options)), copy => Machine.ToCommand("0", copy));

    private static T Checked<T>(string what, Func<T> copy, Func<T, Command> command)
    {
        try
        {
            var taken = copy();
            _ = FrameCodec.Encode(command(taken));
            return taken;
        }
        catch (Exception e) when (e is not EyePopException)
        {
            // Only the caller's values are read here, so whatever failed is one of them. The message shows none: it could be a secret.
            throw new EyePopException(ErrorKind.InvalidConfig, $"{what} holds a value JSON cannot hold, such as NaN, or a null where a value is needed", inner: e);
        }
    }

    private static JsonObject? Copy(JsonObject? json) => (JsonObject?)json?.DeepClone();

    private static SourceOptions Copy(SourceOptions options) => options with
    {
        Params = options.Params?.Select(p => p with { Values = Copy(p.Values)!, Raw = Copy(p.Raw) }).ToList(),
        Roi = Copy(options.Roi),
        Camera = Copy(options.Camera),
    };

    private static SourceDefaults? Copy(SourceDefaults? defaults) => defaults is null
        ? null
        : defaults with { Camera = Copy(defaults.Camera), Roi = Copy(defaults.Roi), Raw = Copy(defaults.Raw) };

    private static PopDepthMap? Copy(PopDepthMap? depthMap) => depthMap is null ? null : depthMap with { Raw = Copy(depthMap.Raw) };

    private static Roi? Copy(Roi? roi) => roi switch
    {
        null => null,
        RoiRectangle rectangle => rectangle with { Raw = Copy(rectangle.Raw) },
        RoiContour contour => contour with { Points = contour.Points.Select(p => p with { Raw = Copy(p.Raw) }).ToList(), Raw = Copy(contour.Raw) },
        _ => throw new InvalidOperationException("Roi has a rectangle and a contour"),
    };

    private static Camera? Copy(Camera? camera) => camera is null
        ? null
        : camera with
        {
            Intrinsics = camera.Intrinsics is { } intrinsics ? intrinsics with { Raw = Copy(intrinsics.Raw) } : null,
            Distortion = camera.Distortion is { } distortion ? distortion with { Raw = Copy(distortion.Raw) } : null,
            Extrinsics = Copy(camera.Extrinsics),
            Raw = Copy(camera.Raw),
        };

    private static CameraExtrinsics? Copy(CameraExtrinsics? extrinsics) => extrinsics is null
        ? null
        : extrinsics with
        {
            Rotation = extrinsics.Rotation is { } rotation ? rotation with { Raw = Copy(rotation.Raw) } : null,
            Translation = extrinsics.Translation is { } translation ? translation with { Raw = Copy(translation.Raw) } : null,
            Raw = Copy(extrinsics.Raw),
        };
}
