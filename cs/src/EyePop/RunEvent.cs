using System.Text.Json.Nodes;

namespace EyePop;

/// <summary>What a run gives while it plays: a <see cref="Result"/>, a <see cref="Status"/> or a <see cref="RunEnd"/>.</summary>
public abstract record RunEvent;

/// <summary>One answer of a run, in the same shape for every source.</summary>
public sealed record Result : RunEvent
{
    /// <summary>What the run was given.</summary>
    public required object Source { get; init; }

    /// <summary>All of a photo's predictions, or one prediction of an address.</summary>
    public IReadOnlyList<Prediction> Predictions { get; init; } = [];

    /// <summary>0 when none were used, and the total so far for an address.</summary>
    public double ComputeUnits { get; init; }

    /// <summary>Set only in a list, on an item that failed.</summary>
    public EyePopException? Error { get; init; }

    /// <summary>The recording the predictions belong to. Only from a source that records. A livestream that reconnects starts a new recording, with a new id.</summary>
    public string? MediaId { get; init; }
}

/// <summary>What a run waits for, or a warning about it. It never ends the run.</summary>
public sealed record Status : RunEvent
{
    /// <summary>One of <see cref="StatusState"/>, or a newer state from EyePop.</summary>
    public required string State { get; init; }

    /// <summary>EyePop's words for the state, when it sent some.</summary>
    public string? Message { get; init; }

    /// <summary>The ability that waits, when one does.</summary>
    public string? Ability { get; init; }

    /// <summary>For <see cref="StatusState.Retrying"/>: why the last try failed.</summary>
    public EyePopException? Error { get; init; }

    /// <summary>For <see cref="StatusState.Retrying"/>: the wait before the next try.</summary>
    public TimeSpan? RetryIn { get; init; }

    /// <summary>For <see cref="StatusState.Dropped"/>: how many predictions EyePop left out.</summary>
    public long? Count { get; init; }

    /// <summary>For <see cref="StatusState.Warning"/>: EyePop's details, such as its code and what was measured.</summary>
    public JsonObject? Info { get; init; }

    /// <summary>For <see cref="StatusState.Recording"/>: the id that reads the recording back.</summary>
    public string? MediaId { get; init; }
}

/// <summary>The known values of <see cref="Status.State"/>. EyePop may send others.</summary>
public static class StatusState
{
    /// <summary>A try failed, and the SDK tries again.</summary>
    public const string Retrying = "retrying";

    /// <summary>A source that records started. <see cref="Status.MediaId"/> names its recording.</summary>
    public const string Recording = "recording";

    /// <summary>An ability waits in line for its model.</summary>
    public const string Queued = "queued";

    /// <summary>EyePop is adding capacity for an ability's model.</summary>
    public const string Scaling = "scaling";

    /// <summary>An ability's model is loading.</summary>
    public const string Warming = "warming";

    /// <summary>An ability's model is at work.</summary>
    public const string Processing = "processing";

    /// <summary>Something went wrong that does not stop the run.</summary>
    public const string Warning = "warning";

    /// <summary>EyePop left out predictions of a livestream that was read too slowly.</summary>
    public const string Dropped = "dropped";
}

/// <summary>How a run ended.</summary>
public sealed record RunEnd : RunEvent
{
    /// <summary>What EyePop reported for the run. A dropped connection can leave out its last few seconds.</summary>
    public required double ComputeUnits { get; init; }

    /// <summary>Why the run is over.</summary>
    public required RunEndReason Reason { get; init; }

    /// <summary>For a livestream: the frames EyePop skipped to keep up, as far as it reported them, over every reconnect. Null when it reported none.</summary>
    public long? DroppedFrames { get; init; }
}

/// <summary>Why a run is over.</summary>
public enum RunEndReason
{
    /// <summary>The run reached its end.</summary>
    Eos,

    /// <summary>The run was stopped.</summary>
    Stopped,

    /// <summary>Another source took the run's place.</summary>
    Preempted,
}
