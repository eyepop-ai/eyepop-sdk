using System.Runtime.CompilerServices;
using EyePop.Core;
using EyePop.Shell;

namespace EyePop;

/// <summary>
/// A function the SDK calls for each Message or Event of one type. Make one with <see cref="On{T}(Func{T, Task})"/>,
/// which also takes a <see cref="ValueTask"/> function or a plain one, and pass it to <see cref="Pipeline.ConnectAsync(Pop, Config, IEnumerable{Handler}, CancellationToken)"/> or <see cref="Pipeline.RunOnce(Pop, Source, Config, IEnumerable{Handler})"/>.
/// </summary>
public abstract class Handler
{
    private Handler(string type) => Type = type;

    /// <summary>The wire name of the type it is registered for.</summary>
    internal string Type { get; }

    internal abstract ValueTask Handle(object notice);

    /// <summary>
    /// Registers <paramref name="handler"/> for one type. Handlers of a type run in the order they were passed, each awaited before
    /// the next.
    /// <para>The function may return a <see cref="Task"/> or a <see cref="ValueTask"/>, which the SDK awaits, or nothing. A lambda that
    /// returns anything else that can be awaited, such as a <c>ValueTask&lt;TResult&gt;</c> or the result of <c>ConfigureAwait</c>, is not
    /// awaited: write it as <c>async</c>. Neither is an <c>async void</c> method.</para>
    /// <para>A Message handler is called for each Message a Run's reader pulls, before the reader gets it, so a Message that reaches
    /// three Runs calls it three times. A Run holds at most one unread message of each of the types
    /// retrying, reconnecting, reconnected, queued and start, so a handler whose reader falls behind gets only the newest
    /// of each. It never reads by itself: <see cref="Run.DrainAsync"/> does. If it throws, the read
    /// fails with its exception, the handlers after it are not called, and the source is cancelled.</para>
    /// <para>An Event handler is called when the Pipeline's state changes, whether or not a Run is read. If an
    /// <see cref="Protocol.OpenedEvent"/> handler throws, connecting fails with its exception. If a
    /// <see cref="Protocol.FailedEvent"/> or <see cref="Protocol.ClosedEvent"/> handler throws, the others still run, and
    /// <see cref="Pipeline.CloseAsync"/> throws the first such exception once it has closed. Closing waits for
    /// these handlers, so one that waits for other code that closes the Pipeline, or for the reader of a
    /// <see cref="Pipeline.RunOnce(Pop, Source, Config, IEnumerable{Handler})"/> Run, waits forever. It may close or dispose the Pipeline itself.</para>
    /// </summary>
    /// <typeparam name="T">A Message type a Run delivers, such as <see cref="Protocol.ReconnectingMessage"/>, or an Event type, such as <see cref="Protocol.FailedEvent"/>. Not a base type: <see cref="Protocol.RunMessage"/> is refused.</typeparam>
    /// <param name="handler">The function to call.</param>
    /// <exception cref="ArgumentException"><typeparamref name="T"/> is neither a Message nor an Event type.</exception>
    [OverloadResolutionPriority(2)]
    public static Handler On<T>(Func<T, Task> handler) where T : class
    {
        ArgumentNullException.ThrowIfNull(handler);
        return Make(HandlerTasks.Awaiting(handler));
    }

    /// <inheritdoc cref="On{T}(Func{T, Task})"/>
    [OverloadResolutionPriority(1)]
    public static Handler On<T>(Func<T, ValueTask> handler) where T : class
    {
        ArgumentNullException.ThrowIfNull(handler);
        return Make(handler);
    }

    /// <inheritdoc cref="On{T}(Func{T, Task})"/>
    public static Handler On<T>(Action<T> handler) where T : class
    {
        ArgumentNullException.ThrowIfNull(handler);
        return Make<T>(notice =>
        {
            handler(notice);
            return default;
        });
    }

    private static Typed<T> Make<T>(Func<T, ValueTask> handler) where T : class =>
        NoticeTypes.Names.TryGetValue(typeof(T), out var type)
            ? new Typed<T>(type, handler)
            : throw new ArgumentException($"{typeof(T).Name} is not a type a handler can take: use one Message type, such as ReconnectingMessage, or one Event type, such as FailedEvent", nameof(T));

    private sealed class Typed<T>(string type, Func<T, ValueTask> handler) : Handler(type) where T : class
    {
        internal override ValueTask Handle(object notice) => handler((T)notice);
    }
}
