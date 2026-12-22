using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using EyePop.Protocol;

namespace EyePop.Shell;

/// <summary>The feed of a Run that could not start: its reader gets the failure, unwrapped.</summary>
internal sealed class FailedFeed(string id, Exception failure) : IRunFeed
{
    private readonly ExceptionDispatchInfo _failure = ExceptionDispatchInfo.Capture(failure);

    public string Id => id;

    public async IAsyncEnumerable<RunMessage> Read([EnumeratorCancellation] CancellationToken ct)
    {
        await Task.CompletedTask.ConfigureAwait(false);
        _failure.Throw();
        yield break;
    }

    public void Cancel() { }

    public ValueTask DisposeAsync() => default;
}
