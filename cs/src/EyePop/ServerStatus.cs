using System.Text.Json;

namespace EyePop;

internal static class ServerStatus
{
    public static Status? StatusOf(Message message) =>
        message switch
        {
            { Status: { } status } => new Status { State = status.State, Message = status.Message, Ability = status.Ability },
            { Warning: { } warning } => new Status { State = StatusState.Warning, Message = warning.Message, Info = JsonSerializer.SerializeToNode(warning.Info, Json.Options)?.AsObject() },
            { Dropped: { } dropped } => new Status { State = StatusState.Dropped, Count = dropped.Count ?? 0 },
            _ => null,
        };
}
