namespace EyePop;

internal static class ServerStatus
{
    public static Status? StatusOf(Message message) =>
        message switch
        {
            StatusMessage status => new Status { State = status.State, Message = status.Message, Ability = status.Ability },
            WarningMessage warning => new Status { State = StatusState.Warning, Message = warning.Message, Info = warning.Info },
            DroppedMessage dropped => new Status { State = StatusState.Dropped, Count = dropped.Count },
            _ => null,
        };
}
