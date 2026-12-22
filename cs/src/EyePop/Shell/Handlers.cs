using EyePop.Core;
using EyePop.Protocol;

namespace EyePop.Shell;

/// <summary>The handlers of one Pipeline, in registration order. The core says which ones a notice calls.</summary>
internal sealed class Handlers
{
    private readonly Dictionary<string, Handler> _byId;
    private readonly List<Registration> _registrations;

    public Handlers(IReadOnlyList<Handler> handlers)
    {
        if (handlers is null || handlers.Any(h => h is null))
        {
            throw new ArgumentException("the handlers cannot be null or hold a null", nameof(handlers));
        }
        _byId = handlers.Select((handler, i) => (Id: i.ToString(), handler)).ToDictionary(h => h.Id, h => h.handler);
        _registrations = handlers.Select((handler, i) => new Registration(i.ToString(), handler.Type)).ToList();
    }

    public IEnumerable<Handler> For(object notice, string? runId = null) =>
        _registrations.Count == 0 ? [] : Dispatch.Calls(_registrations, new Notice(NoticeTypes.Names[notice.GetType()], runId)).Select(call => _byId[call.HandlerId]);

    /// <summary>Calls the handlers of a Message one reader pulled. The first that throws stops the rest, and fails the read.</summary>
    public async ValueTask Tell(RunMessage message, string runId)
    {
        foreach (var handler in For(message, runId))
        {
            await handler.Handle(message).ConfigureAwait(false);
        }
    }
}
