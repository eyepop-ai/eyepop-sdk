namespace EyePop;

internal sealed class Connection(Settings settings, Dependencies dependencies, TokenStore tokenStore, Pop pop)
{
    private readonly Lock gate = new();
    private Task<PipelineSocket>? opening;

    public Task<PipelineSocket> SocketAsync(CancellationToken cancellationToken)
    {
        lock (gate)
        {
            if (opening is null || IsOver(opening))
                opening = OpenAsync();
            return opening.WaitAsync(cancellationToken);
        }
    }

    public async Task CloseAsync()
    {
        Task<PipelineSocket>? current;
        lock (gate)
            current = opening;
        if (current is null)
            return;

        try
        {
            var socket = await current.ConfigureAwait(false);
            socket.Quit();
        }
        catch (EyePopException)
        {
        }
    }

    private static bool IsOver(Task<PipelineSocket> opening) =>
        opening.IsFaulted || opening.IsCanceled || (opening.IsCompletedSuccessfully && opening.Result.Closed.IsCompleted);

    private async Task<PipelineSocket> OpenAsync()
    {
        var token = await tokenStore.TokenAsync(CancellationToken.None).ConfigureAwait(false);
        var socket = await PipelineSocket.OpenAsync(
            settings.PipelineUrl,
            token,
            () => tokenStore.Refuse(token),
            settings.Timeout,
            dependencies,
            CancellationToken.None).ConfigureAwait(false);
        try
        {
            await Retry.TryOnceAsync(
                tryCancellation => SetPopAsync(socket, tryCancellation),
                settings.Timeout,
                dependencies.TimeProvider,
                CancellationToken.None).ConfigureAwait(false);
        }
        catch
        {
            socket.Quit();
            throw;
        }
        return socket;
    }

    private async Task<bool> SetPopAsync(PipelineSocket socket, CancellationToken cancellationToken)
    {
        var setPop = new SetPop { Type = SetPopType.SetPop, Id = "pop", Pop = pop };
        await socket.AskAsync(
            setPop,
            (message, _) => ValueTask.FromResult(message.Result is not null),
            media: null,
            cancellationToken).ConfigureAwait(false);
        return true;
    }
}
