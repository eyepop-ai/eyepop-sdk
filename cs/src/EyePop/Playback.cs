using System.Text.Json;

namespace EyePop;

internal sealed record Playback(
    long UnitsBefore,
    long UnitsNow,
    RunEndReason Reason,
    long? FramesDroppedBefore = null,
    long? FramesDroppedNow = null,
    string? MediaId = null)
{
    public static readonly Playback New = new(0, 0, RunEndReason.Stopped);

    public static Step OnMessage(Playback playback, Message message, object source) =>
        message switch
        {
            { Usage: { } usage } => new Step(Counted(playback, usage.MilliComputeUnits ?? 0)),
            { End: { } end } => new Step(Ended(playback, end)),
            { Prediction: { } prediction } => new Step(playback, ResultOf(playback, prediction, source)),
            { Start: { } start } => new Step(playback with { MediaId = start.MediaId }, ServerStatus.StatusOf(message)),
            { Warning: { } warning } => new Step(Warned(playback, warning), ServerStatus.StatusOf(message)),
            _ => new Step(playback, ServerStatus.StatusOf(message)),
        };

    public static Playback OnDrop(Playback playback) =>
        playback with
        {
            UnitsBefore = playback.UnitsBefore + playback.UnitsNow,
            UnitsNow = 0,
            FramesDroppedBefore = SumOfReported([playback.FramesDroppedBefore, playback.FramesDroppedNow]),
            FramesDroppedNow = null,
        };

    public static RunEnd EndOf(Playback playback) =>
        new()
        {
            ComputeUnits = ComputeUnitsOf(playback),
            Reason = playback.Reason,
            DroppedFrames = SumOfReported([playback.FramesDroppedBefore, playback.FramesDroppedNow]),
        };

    public static long? SumOfReported(IReadOnlyCollection<long?> counts) =>
        counts.Any(count => count is not null) ? counts.Sum() : null;

    private static Playback Counted(Playback playback, long milliComputeUnits) => playback with { UnitsNow = milliComputeUnits };

    private static Playback Ended(Playback playback, EndMessage end)
    {
        var counted = Counted(playback, end.MilliComputeUnits ?? playback.UnitsNow);
        var reason = end.Reason switch
        {
            Protocol.Reason.Eos => RunEndReason.Eos,
            Protocol.Reason.Preempted => RunEndReason.Preempted,
            _ => playback.Reason,
        };
        return counted with { Reason = reason, FramesDroppedNow = end.DroppedFrames ?? playback.FramesDroppedNow };
    }

    private static Playback Warned(Playback playback, WarningMessage warning) =>
        playback with { FramesDroppedNow = FramesDroppedIn(warning) ?? playback.FramesDroppedNow };

    private static long? FramesDroppedIn(WarningMessage warning)
    {
        var info = JsonSerializer.SerializeToElement(warning.Info, Json.Options);
        var tellsOfDroppedFrames = info.ValueKind is JsonValueKind.Object
            && info.TryGetProperty("code", out var code)
            && code.ValueKind is JsonValueKind.String
            && code.ValueEquals("frames_dropped");
        return tellsOfDroppedFrames
            && info.TryGetProperty("total", out var total)
            && total.ValueKind is JsonValueKind.Number
            && total.TryGetInt64(out var frames)
                ? frames
                : null;
    }

    private static Result ResultOf(Playback playback, PredictionMessage message, object source) =>
        new()
        {
            Source = source,
            Predictions = [message.Prediction.WithObjectsListed()],
            ComputeUnits = ComputeUnitsOf(playback),
            MediaId = playback.MediaId,
        };

    private static double ComputeUnitsOf(Playback playback) => (playback.UnitsBefore + playback.UnitsNow) / 1000.0;
}

internal sealed record Step(Playback Playback, RunEvent? RunEvent = null);
