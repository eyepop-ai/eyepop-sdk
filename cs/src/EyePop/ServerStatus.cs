using System.Text.Json;

namespace EyePop;

internal static class ServerStatus
{
    public static Status? StatusOf(Message message) =>
        message switch
        {
            { Status: { } status } => new Status { State = status.State, Message = status.Message, Ability = status.Ability },
            { Warning: { } warning } => new Status { State = StatusState.Warning, Message = warning.Message, Info = JsonSerializer.SerializeToNode(warning.Info, Json.Options)?.AsObject() },
            { Start.MediaId: { Length: > 0 } mediaId } => new Status { State = StatusState.Recording, MediaId = mediaId },
            { Dropped: { } dropped } => new Status { State = StatusState.Dropped, Count = dropped.Count ?? 0 },
            _ => null,
        };
}
