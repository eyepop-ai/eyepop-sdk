using System.Collections.Immutable;
using System.Text.Json.Nodes;
using EyePop.Protocol;

namespace EyePop.Core;

internal enum Phase { Idle, Connecting, BackingOff, Open, Closed }

/// <summary>Where a source is in being sent.</summary>
internal enum SendState
{
    /// <summary>Sent once, or not sent yet (a waiting source).</summary>
    Sent,

    /// <summary>Sent for the second time or later, and not answered yet. If the server refuses it for lack of room it goes back to the head of the waiting list.</summary>
    SentAgain,

    /// <summary>Waiting out the delay of its <see cref="TimerKind.Resend"/> timer; it is not on the server.</summary>
    AwaitingResend,
}

/// <summary>Why a source is stopping. A cancel wins over a failed stream, whichever came first.</summary>
internal abstract record StopCause
{
    private StopCause() { }

    public sealed record None : StopCause;

    /// <summary>The caller cancelled it.</summary>
    public sealed record Cancelled : StopCause;

    /// <summary>The caller's own upload stream failed with Cause.</summary>
    public sealed record StreamFailed(Exception Cause) : StopCause;
}

/// <summary>
/// Stopping: it has a <see cref="StopCause"/> other than None. It is never sent again, so its Run ends when the server
/// answers or at the next reconnect, in the way <see cref="Machine"/> decides.
/// </summary>
/// <remarks>Accepted: the server answered result or sent a message for it at least once, so it has held a slot. Only such a source may go back ahead of the waiting list, or bypass its limit.</remarks>
internal sealed record OpenSource(string Id, Source Source, SendState Send = SendState.Sent, bool Accepted = false)
{
    public StopCause Stop { get; init; } = new StopCause.None();

    public bool Stopping => Stop is not StopCause.None;
}

/// <summary>A command whose answer has not come. A reconnect sends it again.</summary>
internal sealed record PendingCommand(string Id, Command Command, bool SentByReconnect);

/// <summary>
/// One upload being sent in chunks, or, with a Header, one combined upload waiting for its bytes. The content
/// stays in the Source: the core never reads a stream.
/// </summary>
internal sealed record UploadTask(string Id, int Token, int? Member, UploadContent Content, long Credit = 0, bool Requested = false, SetSource? Header = null, long Sent = 0);

internal sealed record State
{
    public required Settings Settings { get; init; }
    public Phase Phase { get; init; } = Phase.Idle;

    /// <summary>The last pop that applied.</summary>
    public Pop? Pop { get; init; }

    /// <summary>Set when the pop a reconnect sent failed: the Pipeline waits for a setPop that works.</summary>
    public EyePopException? PopError { get; init; }

    public ImmutableList<OpenSource> Sources { get; init; } = ImmutableList<OpenSource>.Empty;
    public ImmutableList<PendingCommand> Pending { get; init; } = ImmutableList<PendingCommand>.Empty;
    public WaitingList Waiting { get; init; } = new();
    public ImmutableList<UploadTask> Uploads { get; init; } = ImmutableList<UploadTask>.Empty;

    /// <summary>Ids of commands and Runs share one counter, so no id repeats for the Pipeline's life.</summary>
    public int NextId { get; init; } = 1;

    /// <summary>
    /// Counts connects: it goes up when the step emits a <see cref="Output.Connect"/>. A <see cref="Input.Bound"/> input
    /// from an earlier socket or attempt carries an older epoch and is dropped.
    /// </summary>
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

    /// <summary>
    /// An input the shell reports about one socket or connect attempt, stamped with the <see cref="State.Epoch"/> it
    /// got from the object that produced it (the Connect output, the socket it opened, the read it ran), never from
    /// the current state. The step drops one whose epoch is not the state's.
    /// </summary>
    public abstract record Bound(int Epoch) : Input;

    public sealed record Received(int Epoch, IMessage Message) : Bound(Epoch);
    public sealed record Failed(int Epoch, Failure Failure) : Bound(Epoch);

    /// <summary>A frame the shell could not decode. The socket stays open.</summary>
    public sealed record Malformed(int Epoch, string Reason) : Bound(Epoch);

    /// <summary>The shell exchanged the key for a token that expires at ExpiresAt, for the Connect with this epoch.</summary>
    public sealed record Exchanged(int Epoch, DateTimeOffset ExpiresAt) : Bound(Epoch);

    /// <summary>
    /// The shell is about to wait for a frame from this socket, having passed its demand gate. The step starts the
    /// liveness clock; any frame, malformed ones included, stops it.
    /// </summary>
    public sealed record Reading(int Epoch) : Bound(Epoch);

    /// <summary>The socket of the Connect with this epoch is open. The step answers <see cref="Output.Accept"/> if it wants it.</summary>
    public sealed record Opened(int Epoch) : Bound(Epoch);

    /// <summary>The delay of a timer the core armed with <see cref="Output.StartTimer"/> has run out.</summary>
    public sealed record Elapsed(int TimerId) : Input;

    /// <summary>The answer to <see cref="Output.ReadUpload"/>: the bytes read, and whether the content ended.</summary>
    public sealed record UploadRead(int Epoch, string Id, int Token, int? Member, ReadOnlyMemory<byte> Data, bool Last) : Bound(Epoch);

    /// <summary>The answer to <see cref="Output.ReadUpload"/> when the caller's own stream failed to open or read: the Cause is what it threw.</summary>
    public sealed record UploadFailed(int Epoch, string Id, int Token, Exception Cause) : Bound(Epoch);
}

internal abstract record Output
{
    private Output() { }

    public sealed record Send(Frame Frame) : Output;

    /// <summary>
    /// Read up to Count bytes of an upload's content (all of it when Whole) and answer with <see cref="Input.UploadRead"/>,
    /// echoing Epoch (which socket) and Token (which upload: a source sent again gets a new one). When the caller's
    /// stream fails, the answer is <see cref="Input.UploadFailed"/> instead.
    /// </summary>
    public sealed record ReadUpload(int Epoch, string Id, int Token, int? Member, UploadContent Content, long Count, bool Whole) : Output;

    public sealed record Deliver(string RunId, RunMessage Message) : Output;

    /// <summary>The Run has nothing more to deliver, and this is its one outcome: the exception it ends with, or none when it ended normally or because the caller cancelled it. FromCaller: the exception is the failure of the caller's own stream, which is never the SDK's last error.</summary>
    public sealed record CloseRun(string RunId, Exception? Error, bool FromCaller = false) : Output;

    /// <summary>The id the state gave to the command or Run the input made.</summary>
    public sealed record Issued(string Id) : Output;

    public sealed record Completed(string CommandId, JsonNode Result) : Output;
    public sealed record CommandFailed(string CommandId, EyePopException Error) : Output;

    /// <summary>
    /// Open a socket now. Exchange: exchange the key first, because it is forced, there is no token or the one the shell
    /// holds has less than <see cref="Settings.TokenMargin"/> left; otherwise the shell uses the token it holds. Epoch goes
    /// on everything the attempt reports.
    /// </summary>
    public sealed record Connect(int Epoch, bool Exchange) : Output;

    /// <summary>
    /// First output for an <see cref="Input.Opened"/> the step wants: the shell keeps the socket. Without it the shell
    /// closes the socket it just opened.
    /// </summary>
    public sealed record Accept(int Epoch) : Output;

    /// <summary>
    /// Close the socket if one is open, abandon a connect that is in flight, and stay without a socket until the
    /// next command. After a <c>quit</c> frame the shell must flush it before closing. Timers are not touched: the
    /// step cancels them with <see cref="CancelTimer"/>.
    /// </summary>
    /// <param name="SocketFailed">The socket being let go already failed or was closed by the server, so there is nothing to flush and the shell closes it at once instead of draining it.</param>
    public sealed record GoIdle(bool SocketFailed = false) : Output;

    /// <summary>Close the socket if one is open. The Pipeline keeps going: a Connect follows or the input says why not.</summary>
    public sealed record CloseSocket : Output;

    /// <summary>Answer with <see cref="Input.Elapsed"/> after Delay, unless the step cancels it first.</summary>
    public sealed record StartTimer(int Id, TimeSpan Delay) : Output;

    public sealed record CancelTimer(int Id) : Output;
}

/// <summary>
/// What the pure core is given besides the input: the wall clock (for when a token expires, which is a wall-clock time),
/// a monotonic reading (Elapsed, since an origin of the shell's choosing; every duration the core measures uses it, so
/// a jump of the wall clock cannot end a window early), and a random value in [0, 1).
/// </summary>
internal sealed record Moment(DateTimeOffset Now, double Random, TimeSpan Elapsed);

/// <summary>The state after a step so far, and the outputs it has produced, in order.</summary>
internal sealed record Step(State State, ImmutableList<Output> Outputs)
{
    public Step Emit(Output output) => this with { Outputs = Outputs.Add(output) };

    public Step With(State state) => this with { State = state };
}
