using System.Collections.Immutable;
using System.Text.Json.Nodes;
using EyePop.Protocol;

namespace EyePop.Core;

internal enum Phase { Idle, Connecting, BackingOff, Open, Closed }

internal enum SendState
{
    Sent,

    /// <summary>Sent again and unanswered; a refusal for lack of room puts it back at the head of the waiting list.</summary>
    SentAgain,

    AwaitingResend,
}

/// <summary>Why a source is stopping. A cancel wins over a failed stream.</summary>
internal abstract record StopCause
{
    private StopCause() { }

    public sealed record None : StopCause;

    public sealed record Cancelled : StopCause;

    public sealed record StreamFailed(Exception Cause) : StopCause;
}

/// <remarks>Accepted: the server answered or sent a message for it, so it has held a slot; only such a source may go back ahead of the waiting list.</remarks>
internal sealed record OpenSource(string Id, Source Source, SendState Send = SendState.Sent, bool Accepted = false)
{
    public StopCause Stop { get; init; } = new StopCause.None();

    public bool Stopping => Stop is not StopCause.None;
}

internal sealed record PendingCommand(string Id, Command Command, bool SentByReconnect);

/// <summary>An upload sent in chunks, or with a Header a combined upload waiting for its bytes. The core never reads the stream.</summary>
internal sealed record UploadTask(string Id, int Token, int? Member, UploadContent Content, long Credit = 0, bool Requested = false, SetSource? Header = null, long Sent = 0);

internal sealed record State
{
    public required Settings Settings { get; init; }
    public Phase Phase { get; init; } = Phase.Idle;

    public Pop? Pop { get; init; }

    public EyePopException? PopError { get; init; }

    public ImmutableList<OpenSource> Sources { get; init; } = ImmutableList<OpenSource>.Empty;
    public ImmutableList<PendingCommand> Pending { get; init; } = ImmutableList<PendingCommand>.Empty;
    public WaitingList Waiting { get; init; } = new();
    public ImmutableList<UploadTask> Uploads { get; init; } = ImmutableList<UploadTask>.Empty;

    /// <summary>Commands and Runs share one counter, so no id repeats.</summary>
    public int NextId { get; init; } = 1;

    /// <summary>Counts connects. A <see cref="Input.Bound"/> input with an older epoch is dropped.</summary>
    public int Epoch { get; init; }

    public TimerTable Timers { get; init; } = new();
    public Credential Credential { get; init; } = new();
    public Listening Listening { get; init; } = Listening.None;
    public ReconnectSeries Series { get; init; } = new();
    public Diagnostics Diagnostics { get; init; } = new();

    public static State Initial(Settings settings) => new() { Settings = settings };
}

internal abstract record Input
{
    private Input() { }

    public sealed record SetPop(Pop Pop) : Input;
    public sealed record SetSource(Source Source) : Input;
    public sealed record StopSource(string Id) : Input;
    public sealed record GetGraph(GetGraphFormat Format, bool? Verbose = null) : Input;
    public sealed record Ping : Input;
    public sealed record Quit : Input;

    /// <summary>An input about one socket or connect attempt, stamped with the epoch of the object that produced it; the step drops it when stale.</summary>
    public abstract record Bound(int Epoch) : Input;

    public sealed record Received(int Epoch, IMessage Message) : Bound(Epoch);
    public sealed record Failed(int Epoch, Failure Failure) : Bound(Epoch);

    public sealed record Malformed(int Epoch, string Reason) : Bound(Epoch);

    public sealed record Exchanged(int Epoch, DateTimeOffset ExpiresAt) : Bound(Epoch);

    /// <summary>The shell is about to wait for a frame; the step starts the liveness clock, and any frame stops it.</summary>
    public sealed record Reading(int Epoch) : Bound(Epoch);

    public sealed record Opened(int Epoch) : Bound(Epoch);

    public sealed record Elapsed(int TimerId) : Input;

    public sealed record UploadRead(int Epoch, string Id, int Token, int? Member, ReadOnlyMemory<byte> Data, bool Last) : Bound(Epoch);

    public sealed record UploadFailed(int Epoch, string Id, int Token, Exception Cause) : Bound(Epoch);
}

internal abstract record Output
{
    private Output() { }

    public sealed record Send(Frame Frame) : Output;

    /// <summary>Read up to Count bytes of an upload (all when Whole); answered with <see cref="Input.UploadRead"/> or <see cref="Input.UploadFailed"/>. Token tells a source sent again from its earlier send.</summary>
    public sealed record ReadUpload(int Epoch, string Id, int Token, int? Member, UploadContent Content, long Count, bool Whole) : Output;

    public sealed record Deliver(string RunId, RunMessage Message) : Output;

    /// <summary>The Run is over. Error is null for a normal end or a caller cancel; FromCaller marks a failure of the caller's own stream, which is not the SDK's last error.</summary>
    public sealed record CloseRun(string RunId, Exception? Error, bool FromCaller = false) : Output;

    public sealed record Issued(string Id) : Output;

    public sealed record Completed(string CommandId, JsonNode Result) : Output;
    public sealed record CommandFailed(string CommandId, EyePopException Error) : Output;

    /// <summary>Open a socket. Exchange forces a token exchange; otherwise the shell uses the token it holds.</summary>
    public sealed record Connect(int Epoch, bool Exchange) : Output;

    /// <summary>The shell keeps the opened socket; without it the shell closes it.</summary>
    public sealed record Accept(int Epoch) : Output;

    /// <summary>Close the socket, abandon a connect in flight, and stay without a socket until the next command. After a <c>quit</c> frame the shell must flush before closing.</summary>
    /// <param name="SocketFailed">The socket already failed or was closed by the server, so the shell closes it without draining.</param>
    public sealed record GoIdle(bool SocketFailed = false) : Output;

    public sealed record CloseSocket : Output;

    public sealed record StartTimer(int Id, TimeSpan Delay) : Output;

    public sealed record CancelTimer(int Id) : Output;
}

/// <summary>The wall clock (token expiry), a monotonic reading (every measured duration, so a wall-clock jump cannot end a window early) and a random value in [0, 1).</summary>
internal sealed record Moment(DateTimeOffset Now, double Random, TimeSpan Elapsed);

internal sealed record Step(State State, ImmutableList<Output> Outputs)
{
    public Step Emit(Output output) => this with { Outputs = Outputs.Add(output) };

    public Step With(State state) => this with { State = state };
}
