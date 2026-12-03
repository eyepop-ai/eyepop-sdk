using System.Collections.Immutable;
using System.Text.Json.Nodes;
using EyePop.Protocol;

namespace EyePop.Core;

internal enum Phase { Idle, Connecting, BackingOff, Open, Closed }

/// <summary>What a timer the step armed is for, so that its <see cref="Input.Elapsed"/> means something.</summary>
internal abstract record TimerKind
{
    private TimerKind() { }

    /// <summary>The wait before a reconnect opens its socket.</summary>
    public sealed record Backoff : TimerKind;

    /// <summary>Checks that a socket the shell is reading from has not gone silent. It is armed lazily: see <see cref="State.ListeningSince"/>.</summary>
    public sealed record Liveness : TimerKind;

    /// <summary>The backoff before the head of the waiting list is sent again.</summary>
    public sealed record Waiting : TimerKind;

    /// <summary>The backoff before a source is sent again.</summary>
    public sealed record Resend(string SourceId) : TimerKind;
}

/// <summary>A timer the shell runs for the step: it answers with <see cref="Input.Elapsed"/> when Id's delay ran out, unless the step cancelled it.</summary>
internal sealed record ArmedTimer(int Id, TimerKind Kind);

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
/// Stopping: it has a <see cref="StopCause"/> other than None. It is never sent again, so its Job ends when the server
/// answers or at the next reconnect, in the way <see cref="Machine"/> decides.
/// </summary>
/// <remarks>Accepted: the server answered result or sent a message for it at least once, so it has held a slot. Only such a source may go back ahead of the waiting list, or bypass its limit.</remarks>
internal sealed record OpenSource(string Id, Source Source, SendState Send = SendState.Sent, bool Accepted = false)
{
    public StopCause Stop { get; init; } = new StopCause.None();

    public bool Stopping => Stop is not StopCause.None;
}

/// <summary>A source refused for lack of room, in the waiting list. Since is when its wait bound started counting. Returned: it came back from a resend in this connect, so it stays ahead of those that waited before.</summary>
internal sealed record Waiter(string Id, TimeSpan Since, bool Returned = false);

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
    /// <summary>Sources the server refused for lack of room, first in first out. Each is also in <see cref="Sources"/>.</summary>
    public ImmutableList<Waiter> Waiting { get; init; } = ImmutableList<Waiter>.Empty;

    /// <summary>The head of the waiting list, sent and not answered yet. Only one waiter is sent at a time.</summary>
    public string? Probe { get; init; }

    /// <summary>Refusals of the waiting list's head since it was last accepted, which sets the backoff before the next try.</summary>
    public int WaitAttempt { get; init; }

    public ImmutableList<UploadTask> Uploads { get; init; } = ImmutableList<UploadTask>.Empty;

    /// <summary>Ids of commands and Jobs share one counter, so no id repeats for the Pipeline's life.</summary>
    public int NextId { get; init; } = 1;

    /// <summary>
    /// Counts connects: it goes up when the step emits a <see cref="Output.Connect"/>. A <see cref="Input.Bound"/> input
    /// from an earlier socket or attempt carries an older epoch and is dropped.
    /// </summary>
    public int Epoch { get; init; }

    /// <summary>The timers the step has armed and not yet seen elapse or cancelled. An Elapsed for any other id is stale.</summary>
    public ImmutableList<ArmedTimer> Timers { get; init; } = ImmutableList<ArmedTimer>.Empty;

    public int NextTimer { get; init; } = 1;

    /// <summary>When the token the shell holds expires, known from <see cref="Input.Exchanged"/>. The token itself never enters the core.</summary>
    public DateTimeOffset? TokenExpiresAt { get; init; }

    /// <summary>A failure demanded a new token and none has arrived yet, so every connect exchanges, whatever the attempts in between.</summary>
    public bool ExchangeOwed { get; init; }

    /// <summary>
    /// Since when the shell has waited for a frame, set by <see cref="Input.Reading"/> and cleared by any frame. Time the
    /// shell spends not reading (no consumer pulls) is not silence, so it never counts. Null while not reading.
    /// </summary>
    public TimeSpan? ListeningSince { get; init; }

    /// <summary>The step already sent its own ping in this wait for a frame.</summary>
    public bool Probed { get; init; }

    public int Attempt { get; init; }

    /// <summary>
    /// When the current series of failures began, for the give-up limit. A socket that opens does not end the
    /// series: only 30 healthy seconds do.
    /// </summary>
    public TimeSpan? ReconnectingSince { get; init; }

    public TimeSpan? HealthySince { get; init; }
    public bool AfterFailure { get; init; }
    public bool UpgradeRetried { get; init; }

    /// <summary>Every reconnect the step began: each attempt that followed a failure, failed attempts included. A terminal failure, going idle and a give-up are not one.</summary>
    public int Reconnects { get; init; }

    /// <summary>Frames the shell could not decode and skipped, and why the last one failed.</summary>
    public int Malformed { get; init; }

    public string? LastMalformed { get; init; }

    /// <summary>The latest error: the cause of a reconnect or of the end of the Pipeline (even with no source open), what a step reported to a Job or a command, or what the server sent that belongs to neither.</summary>
    public EyePopException? LastError { get; init; }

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

    public sealed record Deliver(string JobId, JobMessage Message) : Output;

    /// <summary>The Job has nothing more to deliver, and this is its one outcome: the exception it ends with, or none when it ended normally or because the caller cancelled it. FromCaller: the exception is the failure of the caller's own stream, which is never the SDK's last error.</summary>
    public sealed record CloseJob(string JobId, Exception? Error, bool FromCaller = false) : Output;

    /// <summary>The id the state gave to the command or Job the input made.</summary>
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
