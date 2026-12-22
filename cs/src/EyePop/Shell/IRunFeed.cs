using EyePop.Protocol;

namespace EyePop.Shell;

/// <summary>Where a <see cref="Run"/> gets its messages. It is read once.</summary>
internal interface IRunFeed : IAsyncDisposable
{
    string Id { get; }

    /// <summary>The messages, each after its handlers were called. Leaving the enumeration early cancels the source.</summary>
    IAsyncEnumerable<RunMessage> Read(CancellationToken ct);

    void Cancel();
}
