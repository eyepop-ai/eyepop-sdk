namespace EyePop;

internal sealed record Playback(long UnitsBefore, long UnitsNow, RunEndReason Reason)
{
    public static readonly Playback New = new(0, 0, RunEndReason.Stopped);

    public static Step OnMessage(Playback playback, Message message, object source) =>
        message switch
        {
            UsageMessage usage => new Step(Counted(playback, usage.MilliComputeUnits)),
            EndMessage end => new Step(Ended(playback, end)),
            PredictionMessage prediction => new Step(playback, ResultOf(playback, prediction, source)),
            StatusMessage status => new Step(playback, new Status { State = status.State, Message = status.Message, Ability = status.Ability }),
            WarningMessage warning => new Step(playback, new Status { State = StatusState.Warning, Message = warning.Message, Info = warning.Info }),
            DroppedMessage dropped => new Step(playback, new Status { State = StatusState.Dropped, Count = dropped.Count }),
            _ => new Step(playback),
        };

    public static Playback OnDrop(Playback playback) =>
        playback with { UnitsBefore = playback.UnitsBefore + playback.UnitsNow, UnitsNow = 0 };

    public static RunEnd EndOf(Playback playback) => new() { ComputeUnits = ComputeUnitsOf(playback), Reason = playback.Reason };

    private static Playback Counted(Playback playback, long milliComputeUnits) => playback with { UnitsNow = milliComputeUnits };

    private static Playback Ended(Playback playback, EndMessage end)
    {
        var counted = Counted(playback, end.MilliComputeUnits ?? playback.UnitsNow);
        var reason = end.Reason switch
        {
            "eos" => RunEndReason.Eos,
            "preempted" => RunEndReason.Preempted,
            _ => playback.Reason,
        };
        return counted with { Reason = reason };
    }

    private static Result ResultOf(Playback playback, PredictionMessage message, object source) =>
        new() { Source = source, Predictions = [message.Prediction], ComputeUnits = ComputeUnitsOf(playback) };

    private static double ComputeUnitsOf(Playback playback) => (playback.UnitsBefore + playback.UnitsNow) / 1000.0;
}

internal sealed record Step(Playback Playback, RunEvent? RunEvent = null);
