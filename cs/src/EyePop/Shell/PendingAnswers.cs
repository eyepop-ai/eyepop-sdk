using System.Text.Json.Nodes;
using EyePop.Core;

namespace EyePop.Shell;

/// <summary>The commands that wait for the server's answer, by the id the core issued. Thread-safe: the table has its own guard.</summary>
internal sealed class PendingAnswers(ReadDemand demand)
{
    private readonly Dictionary<string, TaskCompletionSource<JsonNode>> _answers = new();

    public int Count
    {
        get
        {
            lock (_answers)
            {
                return _answers.Count;
            }
        }
    }

    /// <summary>
    /// Sends a command and returns its answer. <paramref name="send"/> must step the core with the command and pass the id
    /// it issues to the callback, in the same step, so an answer cannot overtake the registration.
    /// </summary>
    public Task<JsonNode> Ask(Action<Action<string>> send, CancellationToken ct)
    {
        var answer = new TaskCompletionSource<JsonNode>(TaskCreationOptions.RunContinuationsAsynchronously);
        string? issued = null;
        send(id =>
        {
            lock (_answers)
            {
                _answers[issued = id] = answer;
            }
        });
        if (!ct.CanBeCanceled)
        {
            return answer.Task;
        }
        // A cancelled command stops counting as demand for the reader; a late answer for its id is then ignored.
        var forget = ct.Register(() =>
        {
            if (issued is not null && Take(issued) is not null)
            {
                demand.Signal();
            }
        });
        answer.Task.ContinueWith(_ => forget.Dispose(), TaskScheduler.Default);
        return answer.Task.WaitAsync(ct);
    }

    public void Complete(string commandId, JsonNode result) => Take(commandId)?.TrySetResult(result);

    public void Fail(string commandId, EyePopException error) => Take(commandId)?.TrySetException(error);

    private TaskCompletionSource<JsonNode>? Take(string commandId)
    {
        lock (_answers)
        {
            return _answers.Remove(commandId, out var answer) ? answer : null;
        }
    }
}
